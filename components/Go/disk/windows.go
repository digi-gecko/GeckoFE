//go:build windows

package disk

import (
	"crypto/sha256"
	"encoding/binary"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"sort"
	"strconv"
	"strings"
	"syscall"
	"time"
	"unicode/utf16"
	"unsafe"
)

const (
	ioctlStorageQueryProperty       = 0x002D1400
	ioctlStorageCheckVerify2        = 0x002D0800
	ioctlDiskGetDriveGeometry       = 0x00070000
	ioctlDiskIsWritable             = 0x00070024
	ioctlDiskGetPartitionInfoEx     = 0x00070048
	ioctlDiskGetDriveLayoutEx       = 0x00070050
	ioctlDiskGetLengthInfo          = 0x0007405C
	ioctlDiskGetDiskAttributes      = 0x000700F0
	ioctlDiskSetDiskAttributes      = 0x0007C0F4
	ioctlVolumeGetVolumeDiskExtents = 0x00560000

	storageDeviceProperty   = 0
	storageDeviceIDProperty = 2

	errorNoMoreFiles        = syscall.Errno(18)
	errorWriteProtect       = syscall.Errno(19)
	errorNotReady           = syscall.Errno(21)
	errorInsufficientBuffer = syscall.Errno(122)
	errorInvalidFunction    = syscall.Errno(1)
	errorBusy               = syscall.Errno(170)
	errorNoMediaInDrive     = syscall.Errno(1112)
)

var (
	kernel32                        = syscall.NewLazyDLL("kernel32.dll")
	queryDosDevice                  = kernel32.NewProc("QueryDosDeviceW")
	getLogicalDrives                = kernel32.NewProc("GetLogicalDrives")
	findFirstVolume                 = kernel32.NewProc("FindFirstVolumeW")
	findNextVolume                  = kernel32.NewProc("FindNextVolumeW")
	findVolumeClose                 = kernel32.NewProc("FindVolumeClose")
	getVolumePathNamesForVolumeName = kernel32.NewProc("GetVolumePathNamesForVolumeNameW")
	setVolumeMountPoint             = kernel32.NewProc("SetVolumeMountPointW")
)

// IsWindowsPE reports whether this is Windows PE; disk changes are refused anywhere else.
func IsWindowsPE() bool {
	key, err := openKey(`SYSTEM\CurrentControlSet\Control\MiniNT`)
	if err != nil {
		return false
	}
	syscall.RegCloseKey(key)
	return true
}

func open(path string, access uint32) (syscall.Handle, error) {
	p, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return syscall.InvalidHandle, err
	}
	return syscall.CreateFile(p, access, syscall.FILE_SHARE_READ|syscall.FILE_SHARE_WRITE, nil, syscall.OPEN_EXISTING, 0, 0)
}

func openDisk(number int, controlWrite bool) (syscall.Handle, error) {
	access := uint32(syscall.GENERIC_READ)
	if controlWrite {
		access |= syscall.GENERIC_WRITE
	}
	h, err := open(`\\.\PhysicalDrive`+strconv.Itoa(number), access)
	if err != nil {
		return h, fmt.Errorf("cannot open disk %d: %w", number, err)
	}
	return h, nil
}

func ioctl(h syscall.Handle, code uint32, input []byte, capacity int) ([]byte, error) {
	output := make([]byte, capacity)
	var in, out *byte
	if len(input) > 0 {
		in = &input[0]
	}
	if capacity > 0 {
		out = &output[0]
	}
	var returned uint32
	if err := syscall.DeviceIoControl(h, code, in, uint32(len(input)), out, uint32(capacity), &returned, nil); err != nil {
		return nil, fmt.Errorf("storage query/control 0x%x failed: %w", code, err)
	}
	if int(returned) > capacity {
		return nil, errors.New("invalid storage response size")
	}
	return output[:returned], nil
}

func property(h syscall.Handle, id uint32) ([]byte, error) {
	query := make([]byte, 12)
	binary.LittleEndian.PutUint32(query, id)
	header, err := ioctl(h, ioctlStorageQueryProperty, query, 8)
	if err != nil {
		return nil, err
	}
	if len(header) != 8 {
		return nil, errors.New("unknown storage descriptor")
	}
	size := binary.LittleEndian.Uint32(header[4:])
	if size < 8 || size > 1<<20 {
		return nil, errors.New("invalid storage descriptor length")
	}
	descriptor, err := ioctl(h, ioctlStorageQueryProperty, query, int(size))
	if err != nil {
		return nil, err
	}
	if len(descriptor) < int(size) {
		return nil, errors.New("truncated storage descriptor")
	}
	return descriptor, nil
}

// inspect reads one disk's identity, geometry and effective access state.
func inspect(h syscall.Handle, number int) (Disk, error) {
	d := Disk{Number: number, Volumes: []string{}}
	descriptor, err := property(h, storageDeviceProperty)
	if err != nil {
		return d, err
	}
	if len(descriptor) < 36 {
		return d, errors.New("unknown device descriptor")
	}
	var text [3]string
	for i, field := range []int{12, 16, 24} {
		if text[i], err = descriptorText(descriptor, field); err != nil {
			return d, err
		}
	}
	d.Model = strings.TrimSpace(text[0] + " " + text[1])
	d.Serial = text[2]
	d.Bus = busName(binary.LittleEndian.Uint32(descriptor[28:]))
	length, err := ioctl(h, ioctlDiskGetLengthInfo, nil, 8)
	if err != nil {
		// A card reader with no card fails the length query with ERROR_NO_MEDIA_IN_DRIVE.
		_, mediaErr := ioctl(h, ioctlStorageCheckVerify2, nil, 0)
		if removableMedia := descriptor[10] != 0; removableMedia && errors.Is(mediaErr, errorNoMediaInDrive) {
			d.NoMedia = true
			d.Identity = fmt.Sprintf("empty-reader:%d:%x", number, sha256.Sum256(descriptor))
			return d, nil
		}
		return d, err
	}
	geometry, err := ioctl(h, ioctlDiskGetDriveGeometry, nil, 24)
	if err != nil {
		return d, err
	}
	if len(length) != 8 || len(geometry) < 24 {
		return d, errors.New("unknown disk length or sector geometry")
	}
	d.Size = int64(binary.LittleEndian.Uint64(length))
	d.SectorSize = int(binary.LittleEndian.Uint32(geometry[20:]))
	if d.SectorSize < 512 || d.SectorSize > 65536 || d.SectorSize&(d.SectorSize-1) != 0 || d.Size <= 0 || d.Size%int64(d.SectorSize) != 0 {
		return d, errors.New("invalid disk size/sector size")
	}
	if d.Identity, err = identity(h, d); err != nil {
		return d, err
	}
	attributes, err := ioctl(h, ioctlDiskGetDiskAttributes, nil, 16)
	if err != nil {
		return d, err
	}
	offline, readOnly, err := decodeAttributes(attributes)
	if err != nil {
		return d, err
	}
	if !offline {
		// The attribute alone is not trusted: confirm the effective write state.
		_, writeErr := ioctl(h, ioctlDiskIsWritable, nil, 0)
		writable := writeErr == nil
		if !writable && !errors.Is(writeErr, errorWriteProtect) {
			return d, fmt.Errorf("effective write protection is unknown: %w", writeErr)
		}
		if readOnly && writable {
			return d, errors.New("read-only attribute conflicts with effective write state")
		}
		readOnly = readOnly || !writable
	}
	d.Offline, d.ReadOnly = boolPtr(offline), boolPtr(readOnly)
	return d, nil
}

// identity hashes the device-ID descriptor, or model and serial for devices (many USB
// bridges) that do not implement the device-ID page.
func identity(h syscall.Handle, d Disk) (string, error) {
	if id, err := property(h, storageDeviceIDProperty); err == nil && len(id) > 12 && binary.LittleEndian.Uint32(id[8:]) != 0 {
		// Some USB bridges report the same generic device-ID page for different drives (seen
		// with a Samsung T5 and a Kingston DataTraveler Max), so model and serial are included.
		return fmt.Sprintf("device-id:%x", sha256.Sum256(append(id, []byte("\x00"+d.Model+"|"+d.Serial)...))), nil
	}
	if d.Serial == "" {
		return "", errors.New("no persistent hardware identifier; this device cannot be safely managed")
	}
	return fmt.Sprintf("serial:%x", sha256.Sum256([]byte(d.Model+"|"+d.Serial))), nil
}

// InspectOpen inspects a disk through a handle the caller already holds open, such as
// geckoimager's evidence handle.
func InspectOpen(f *os.File, number int) (Disk, error) {
	return inspect(syscall.Handle(f.Fd()), number)
}

// Get inspects one disk through a fresh handle, so a replaced device is always detected.
func Get(number int) (Disk, error) {
	h, err := openDisk(number, false)
	if err != nil {
		return Disk{}, err
	}
	defer syscall.CloseHandle(h)
	return inspect(h, number)
}

// List inspects every physical disk. It is fast: no filesystem reads, WMI or boot-media
// search. A disk that cannot be inspected is listed with its Error set.
func List() ([]Disk, error) {
	devices := make([]uint16, 65536)
	n, _, err := queryDosDevice.Call(0, uintptr(unsafe.Pointer(&devices[0])), uintptr(len(devices)))
	if n == 0 {
		return nil, fmt.Errorf("disk enumeration failed: %w", err)
	}
	var disks []Disk
	seen := map[int]bool{}
	for _, name := range strings.Split(string(utf16.Decode(devices[:n])), "\x00") {
		number, ok := strings.CutPrefix(strings.ToLower(name), "physicaldrive")
		value, convErr := strconv.Atoi(number)
		if !ok || convErr != nil || seen[value] {
			continue
		}
		seen[value] = true
		// A disk that fails inspection keeps what was read (model, size) for the examiner.
		d, err := getSettled(value)
		if err != nil {
			d.Number, d.Error, d.Offline, d.ReadOnly = value, describeError(err), nil, nil
			if d.Volumes == nil {
				d.Volumes = []string{}
			}
		}
		disks = append(disks, d)
	}
	sort.Slice(disks, func(i, j int) bool { return disks[i].Number < disks[j].Number })
	counts := map[string]int{}
	for _, d := range disks {
		if d.Known() {
			counts[d.Identity]++
		}
	}
	for i := range disks {
		if disks[i].Known() && counts[disks[i].Identity] > 1 {
			disks[i].Error = duplicateIdentity
		}
	}
	for _, root := range logicalDrives() {
		extents, err := Extents(root)
		if err != nil {
			continue // optical, RAM and network drives have no disk extents
		}
		for i := range disks {
			if slices.Contains(extents, disks[i].Number) {
				disks[i].Volumes = append(disks[i].Volumes, root)
			}
		}
	}
	return disks, nil
}

func describeError(err error) string {
	var errno syscall.Errno
	if errors.As(err, &errno) {
		if errno == errorNoSuchDevice {
			return fmt.Sprintf("Windows lists this disk but says it does not exist (Win32 %d). This happens for a few seconds while a USB disk "+
				"is being connected or disconnected: wait a moment, then press Refresh.", uint32(errno))
		}
		return fmt.Sprintf("%v (Win32 %d)", err, uint32(errno))
	}
	return err.Error()
}

// errorNoSuchDevice (ERROR_NO_SUCH_DEVICE) is what opening a disk gives while it is still arriving
// or already going: Windows has created its PhysicalDrive name but not the device behind it, as
// seen on 2026-11-20 when a USB stick was plugged in during a refresh.
const errorNoSuchDevice = syscall.Errno(433)

// getSettled is Get, retried for about two seconds while the disk is still arriving.
func getSettled(number int) (Disk, error) {
	d, err := Get(number)
	for attempt := 0; attempt < 4 && errors.Is(err, errorNoSuchDevice); attempt++ {
		time.Sleep(500 * time.Millisecond)
		d, err = Get(number)
	}
	return d, err
}

func logicalDrives() []string {
	mask, _, _ := getLogicalDrives.Call()
	var roots []string
	for i := 0; i < 26; i++ {
		if mask&(1<<i) != 0 {
			roots = append(roots, string(rune('A'+i))+`:\`)
		}
	}
	return roots
}

// Change sets the offline and/or read-only attributes (nil leaves one unchanged) and waits
// until Windows confirms them. It refuses to run outside Windows PE.
func Change(expected Disk, offline, readOnly *bool) (Disk, error) {
	if !IsWindowsPE() {
		return Disk{}, errors.New("disk changes are permitted only in Windows PE")
	}
	if expected.NoMedia {
		return Disk{}, errors.New("empty readers cannot be assigned roles or changed")
	}
	h, err := openDisk(expected.Number, true)
	if err != nil {
		return Disk{}, err
	}
	defer syscall.CloseHandle(h)
	current, err := inspect(h, expected.Number)
	if err != nil {
		return Disk{}, err
	}
	if err := Same(expected, current); err != nil {
		return Disk{}, err
	}
	if _, err := ioctl(h, ioctlDiskSetDiskAttributes, attributeRequest(offline, readOnly), 0); err != nil {
		return Disk{}, err
	}
	var last error
	for deadline := time.Now().Add(5 * time.Second); time.Now().Before(deadline); time.Sleep(100 * time.Millisecond) {
		actual, err := inspect(h, expected.Number)
		switch {
		case errors.Is(err, errorNotReady) || errors.Is(err, errorBusy):
			last = err // the device is still completing the transition
		case err != nil:
			return Disk{}, err
		default:
			if err := Same(expected, actual); err != nil {
				return Disk{}, err
			}
			if (offline == nil || *actual.Offline == *offline) && (readOnly == nil || *actual.ReadOnly == *readOnly) {
				return actual, nil
			}
			last = errors.New("requested disk state was not confirmed")
		}
	}
	return Disk{}, fmt.Errorf("disk %d did not complete its access-state transition: %w", expected.Number, last)
}

// Extents lists the physical disks holding the volume at a drive root such as `D:\`.
func Extents(root string) ([]int, error) {
	if len(root) != 3 || root[1] != ':' || root[2] != '\\' {
		return nil, errors.New("only local drive roots are supported")
	}
	return volumeExtents(`\\.\` + root[:2])
}

func volumeExtents(path string) ([]int, error) {
	h, err := open(path, 0)
	if err != nil {
		return nil, fmt.Errorf("cannot open volume %s: %w", path, err)
	}
	defer syscall.CloseHandle(h)
	p, err := ioctl(h, ioctlVolumeGetVolumeDiskExtents, nil, 65536)
	if err != nil {
		return nil, err
	}
	if len(p) < 8 {
		return nil, errors.New("unknown volume extents")
	}
	count := int(binary.LittleEndian.Uint32(p))
	if count <= 0 || count > 2048 || len(p) < 8+count*24 {
		return nil, errors.New("invalid volume extents")
	}
	var disks []int
	for i := range count {
		// DiskNumber is a DWORD; a RAM disk such as X: reports 0xFFFFFFFF, which is -1 here as in Win32 callers.
		if number := int(int32(binary.LittleEndian.Uint32(p[8+i*24:]))); !slices.Contains(disks, number) {
			disks = append(disks, number)
		}
	}
	return disks, nil
}

// volumes lists every volume GUID path (\\?\Volume{...}\).
func volumes() ([]string, error) {
	name := make([]uint16, 1024)
	search, _, err := findFirstVolume.Call(uintptr(unsafe.Pointer(&name[0])), uintptr(len(name)))
	if syscall.Handle(search) == syscall.InvalidHandle {
		return nil, fmt.Errorf("cannot enumerate volumes: %w", err)
	}
	defer findVolumeClose.Call(search)
	var all []string
	for {
		all = append(all, syscall.UTF16ToString(name))
		if ok, _, err := findNextVolume.Call(search, uintptr(unsafe.Pointer(&name[0])), uintptr(len(name))); ok == 0 {
			if !errors.Is(err, errorNoMoreFiles) {
				return nil, fmt.Errorf("volume enumeration did not complete: %w", err)
			}
			return all, nil
		}
	}
}

func mountPoints(volume string) ([]string, error) {
	v, _ := syscall.UTF16PtrFromString(volume)
	buffer := make([]uint16, 32768)
	var required uint32
	if ok, _, err := getVolumePathNamesForVolumeName.Call(uintptr(unsafe.Pointer(v)), uintptr(unsafe.Pointer(&buffer[0])), uintptr(len(buffer)), uintptr(unsafe.Pointer(&required))); ok == 0 {
		return nil, err
	}
	var points []string
	for start, i := 0, 0; i < len(buffer); i++ {
		if buffer[i] == 0 {
			if i == start {
				break
			}
			points = append(points, syscall.UTF16ToString(buffer[start:i]))
			start = i + 1
		}
	}
	return points, nil
}

// AssignLetters gives drive letters to the eligible data volumes on an online disk. On a
// read-only disk a basic data partition marked "no drive letter" is eligible too; each such
// letter is returned as a note for the log.
func AssignLetters(expected Disk) ([]string, error) {
	var notes []string
	if !IsWindowsPE() {
		return nil, errors.New("drive letters may only be assigned in Windows PE")
	}
	if err := sameAsNow(expected); err != nil {
		return nil, err
	}
	if expected.Offline == nil || *expected.Offline {
		return nil, errors.New("disk must be online before assigning letters")
	}
	var ignore uint64
	if expected.ReadOnly != nil && *expected.ReadOnly {
		ignore = gptNoDriveLetter
	}
	all, err := volumes()
	if err != nil {
		return nil, err
	}
	eligible := 0
	var details []string
	for _, volume := range all {
		path := strings.TrimSuffix(volume, `\`)
		extents, err := volumeExtents(path)
		if errors.Is(err, errorInvalidFunction) {
			continue // not on a disk, such as an empty CD drive
		}
		if err != nil {
			details = append(details, fmt.Sprintf("%s: extent query failed (%v).", volume, err))
			continue
		}
		if len(extents) != 1 || extents[0] != expected.Number {
			continue
		}
		info, err := volumePartitionInfo(path)
		if err != nil {
			details = append(details, fmt.Sprintf("%s: partition information could not be read (%v).", volume, err))
			continue
		}
		reason, err := dataPartitionExclusion(info, ignore)
		if err != nil {
			details = append(details, fmt.Sprintf("%s: partition information could not be read (%v).", volume, err))
			continue
		}
		if reason != "" {
			details = append(details, volume+": "+reason)
			continue
		}
		eligible++
		points, err := mountPoints(volume)
		if err != nil {
			return nil, fmt.Errorf("mount points of %s: %w", volume, err)
		}
		if slices.ContainsFunc(points, func(p string) bool { return len(p) == 3 && p[1] == ':' && p[2] == '\\' }) {
			continue // already has a drive letter
		}
		if err := sameAsNow(expected); err != nil {
			return nil, err
		}
		letter, err := freeDriveLetter()
		if err != nil {
			return nil, err
		}
		l, _ := syscall.UTF16PtrFromString(letter)
		v, _ := syscall.UTF16PtrFromString(volume)
		if ok, _, err := setVolumeMountPoint.Call(uintptr(unsafe.Pointer(l)), uintptr(unsafe.Pointer(v))); ok == 0 {
			return nil, fmt.Errorf("drive letter assignment failed: %w", err)
		}
		actual, err := Get(expected.Number)
		if err != nil {
			return nil, err
		}
		if err := Same(expected, actual); err != nil {
			return nil, err
		}
		if *actual.ReadOnly != *expected.ReadOnly || *actual.Offline {
			return nil, errors.New("disk state changed while assigning letters")
		}
		if gptAttributes(info)&ignore != 0 {
			notes = append(notes, fmt.Sprintf("Partition %d (%s) is marked \"no drive letter\" in its GPT attributes; given %s because the disk is read-only.",
				binary.LittleEndian.Uint32(info[24:]), volume, letter))
		}
	}
	if eligible == 0 {
		details = append([]string{partitionSummary(expected)}, details...)
		return nil, errors.New("Windows did not expose an eligible basic data volume on this disk. The disk access state is still enforced. " +
			"A locked BitLocker volume, hidden partition, or unavailable filesystem driver can prevent volume mounting. " +
			"Physical-disk acquisition does not require a drive letter. Do not format or change partition attributes to resolve this.\n" +
			strings.Join(details[:min(len(details), 8)], "\n"))
	}
	return notes, nil
}

// partitionSummary says what partition table Windows reads on a disk that gave no volume: no
// partitions at all, or partitions that end beyond the end of the disk (as when an HPA or DCO
// was set after partitioning), explain it.
func partitionSummary(d Disk) string {
	h, err := openDisk(d.Number, false)
	if err != nil {
		return "Partition table not read: " + err.Error()
	}
	defer syscall.CloseHandle(h)
	layout, err := driveLayout(h)
	if err != nil {
		return "Partition table not read: " + err.Error()
	}
	partitions, isMBR, err := parseLayout(layout)
	if err != nil {
		return "Partition table not read: " + err.Error()
	}
	return describePartitions(partitions, isMBR, d.Size)
}

func sameAsNow(expected Disk) error {
	actual, err := Get(expected.Number)
	if err != nil {
		return err
	}
	return Same(expected, actual)
}

// volumePartitionInfo is the PARTITION_INFORMATION_EX of a volume's partition.
func volumePartitionInfo(path string) ([]byte, error) {
	h, err := open(path, 0)
	if err != nil {
		return nil, err
	}
	defer syscall.CloseHandle(h)
	return ioctl(h, ioctlDiskGetPartitionInfoEx, nil, 144)
}

func freeDriveLetter() (string, error) {
	used := logicalDrives()
	for letter := 'C'; letter <= 'Z'; letter++ {
		root := string(letter) + `:\`
		if letter != 'X' && !slices.Contains(used, root) {
			return root, nil
		}
	}
	return "", errors.New("no drive letter available")
}

func openKey(path string) (syscall.Handle, error) {
	p, _ := syscall.UTF16PtrFromString(path)
	var key syscall.Handle
	err := syscall.RegOpenKeyEx(syscall.HKEY_LOCAL_MACHINE, p, 0, syscall.KEY_READ, &key)
	return key, err
}

func registryString(key syscall.Handle, name string) string {
	n, _ := syscall.UTF16PtrFromString(name)
	buffer := make([]uint16, 512)
	size := uint32(len(buffer) * 2)
	var kind uint32
	if syscall.RegQueryValueEx(key, n, nil, &kind, (*byte)(unsafe.Pointer(&buffer[0])), &size) != nil || kind != syscall.REG_SZ {
		return ""
	}
	return syscall.UTF16ToString(buffer)
}

// readBootTag returns the GUID in a boot-media tag file, lower case, or "".
func readBootTag(path string) string {
	h, err := open(path, syscall.GENERIC_READ)
	if err != nil {
		return ""
	}
	f := os.NewFile(uintptr(h), path)
	defer f.Close()
	buffer := make([]byte, 128)
	n, _ := f.Read(buffer)
	return parseBootTag(buffer[:n])
}

// duplicateIdentity is the Error of each disk that shares its hardware identity with another.
// Such a disk was fully inspected, so the boot-media search still reads it for the tag.
const duplicateIdentity = "Another connected disk reports the same hardware identity (often two identical USB sticks), so GeckoFE cannot tell them apart. Disconnect one and press Refresh."

// taggedByFAT finds removable disks whose FAT32 volume holds this image's tag, reading the
// volume's root folder directly from the disk. It works when Windows has left the boot medium
// offline and unmounted, where the volume path cannot be opened. Only USB, SD and MMC disks are
// read, and only their partitions' boot sectors and root folders.
func taggedByFAT(expected, tagFile string, details *[]string) []int {
	disks, err := List()
	if err != nil {
		*details = append(*details, "Disk list for the boot-media search failed: "+err.Error())
		return nil
	}
	var tagged []int
	for _, d := range disks {
		if !d.Removable() || d.NoMedia {
			continue
		}
		// A second stick with the boot media's serial must not hide the boot media itself.
		if !d.Known() && !(d.Error == duplicateIdentity && d.Identity != "" && d.Size > 0) {
			*details = append(*details, fmt.Sprintf("Disk %d (%s, %s) was not searched: %s", d.Number, d.Bus, d.Model, d.Error))
			continue
		}
		found, note := diskHoldsTag(d, expected, tagFile)
		if found {
			tagged = append(tagged, d.Number)
		} else {
			*details = append(*details, fmt.Sprintf("Disk %d (%s, %s): %s", d.Number, d.Bus, d.Model, note))
		}
	}
	return tagged
}

// diskHoldsTag reports whether a partition of the disk (or the disk itself, with no partition
// table) is a FAT32 volume with the expected tag, and if not, why.
func diskHoldsTag(d Disk, expected, tagFile string) (bool, string) {
	h, err := openDisk(d.Number, false)
	if err != nil {
		return false, err.Error()
	}
	defer syscall.CloseHandle(h)
	sector := int64(max(512, d.SectorSize))
	// Raw reads must be whole, aligned sectors: read around the request and cut it out.
	read := func(offset int64, length int) ([]byte, error) {
		start := offset / sector * sector
		end := (offset + int64(length) + sector - 1) / sector * sector
		p, err := readSectors(h, start, int(end-start))
		if err != nil {
			return nil, err
		}
		return p[offset-start : offset-start+int64(length)], nil
	}
	offsets := []int64{0}
	if layout, err := driveLayout(h); err == nil {
		if partitions, _, err := parseLayout(layout); err == nil && len(partitions) > 0 {
			offsets = offsets[:0]
			for _, p := range partitions {
				offsets = append(offsets, p.offset)
			}
		}
	}
	notes := []string{}
	for _, offset := range offsets {
		data, err := readFATFile(read, offset, tagFile, bootTagShortName, 128)
		switch tag := parseBootTag(data); {
		case err != nil:
			notes = append(notes, fmt.Sprintf("at byte %d: %v", offset, err))
		case tag == expected:
			return true, ""
		case tag != "":
			notes = append(notes, "holds the tag of a different GeckoFE build")
		default:
			notes = append(notes, "the tag file is not a valid boot-media tag")
		}
	}
	return false, "no matching boot-media tag (" + strings.Join(notes, "; ") + ")"
}

// driveLayout reads DRIVE_LAYOUT_INFORMATION_EX, growing the buffer as needed.
func driveLayout(h syscall.Handle) ([]byte, error) {
	for entries := 16; ; entries *= 2 {
		layout, err := ioctl(h, ioctlDiskGetDriveLayoutEx, nil, layoutHeaderSize+entries*partitionEntrySize)
		if !errors.Is(err, errorInsufficientBuffer) || entries >= 256 {
			return layout, err
		}
	}
}

// BootDisk identifies the disk GeckoFE booted from. tagPath is this image's own copy of
// the per-build boot-media tag; tagFile is its name at the root of the boot media.
func BootDisk(tagPath, tagFile string) (int, error) {
	var source, firmware string
	if key, err := openKey(`SYSTEM\CurrentControlSet\Control`); err == nil {
		source = registryString(key, "PEBootRamdiskSourceDrive")
		firmware = registryString(key, "FirmwareBootDevice")
		syscall.RegCloseKey(key)
	}
	expected := readBootTag(tagPath)
	if letter := strings.ToUpper(source + "  ")[0]; len(source) >= 2 && source[1] == ':' && letter >= 'A' && letter <= 'Z' && letter != 'X' {
		// The letter Windows PE booted from is trusted only while it still carries this image's tag:
		// once the boot media is removed, another disk mounted later can be given the same letter.
		root := source[:2] + `\`
		if expected == "" || readBootTag(root+tagFile) == expected {
			extents, err := Extents(root)
			if err != nil {
				return -1, err
			}
			if len(extents) != 1 {
				return -1, errors.New("boot disk mapping is ambiguous")
			}
			return extents[0], nil
		}
	}
	// NoAutoMount/SanPolicy can leave the boot medium without a letter, and the boot letter may now
	// belong to another disk: match the per-build tag instead.
	if expected == "" {
		return -1, fmt.Errorf("cannot positively identify boot media. Windows PE did not report a boot source drive letter and this image has no boot-media tag (%s). Rebuild the GeckoFE media", tagPath)
	}
	var details []string
	firmwareDisk := -1
	if firmware != "" && !strings.ContainsAny(firmware, `\/`+"\x00") {
		arcPath := `\\?\GLOBALROOT\ArcName\` + firmware
		switch extents, err := volumeExtents(arcPath); {
		case err != nil:
			details = append(details, "Firmware boot device could not be mapped: "+err.Error())
		case len(extents) != 1:
			details = append(details, fmt.Sprintf("Firmware boot device spans %d disks.", len(extents)))
		case readBootTag(arcPath+`\`+tagFile) != expected:
			details = append(details, fmt.Sprintf("Firmware boot device (disk %d) does not carry this image's boot-media tag.", extents[0]))
		default:
			firmwareDisk = extents[0]
		}
	} else {
		details = append(details, "Firmware boot device is not reported.")
	}
	if source != "" {
		details = append(details, fmt.Sprintf("Windows PE reported the boot source as %q, which does not hold this image's boot-media tag.", source))
	}
	tagged := taggedRemovableDisks(expected, tagFile, &details)
	if len(tagged) == 0 {
		// The boot medium may be offline and unmounted (SAN policy): read its FAT32 volume directly.
		tagged = taggedByFAT(expected, tagFile, &details)
	}
	if firmwareDisk >= 0 {
		if len(tagged) > 1 || (len(tagged) == 1 && tagged[0] != firmwareDisk) {
			return -1, errors.New("boot disk mapping is ambiguous: the firmware boot device and the tagged boot media disagree")
		}
		return firmwareDisk, nil
	}
	switch len(tagged) {
	case 1:
		return tagged[0], nil
	case 0:
		return -1, fmt.Errorf("cannot positively identify boot media. Boot from the GeckoFE USB/SD media created by this build.\n%s", strings.Join(details[:min(len(details), 8)], "\n"))
	default:
		return -1, fmt.Errorf("boot disk mapping is ambiguous: %d removable disks carry this image's boot-media tag. Remove the duplicate GeckoFE media and press Refresh", len(tagged))
	}
}

// taggedRemovableDisks finds removable disks whose volume carries the boot-media tag. Only
// removable buses are probed, so internal evidence filesystems are never read here.
func taggedRemovableDisks(expected, tagFile string, details *[]string) []int {
	all, err := volumes()
	if err != nil {
		*details = append(*details, err.Error())
		return nil
	}
	removable := map[int]bool{}
	var tagged []int
	for _, volume := range all {
		extents, err := volumeExtents(strings.TrimSuffix(volume, `\`))
		if err != nil || len(extents) != 1 {
			continue
		}
		number := extents[0]
		isRemovable, seen := removable[number]
		if !seen {
			d, err := Get(number)
			isRemovable = err == nil && d.Removable()
			removable[number] = isRemovable
		}
		if isRemovable && readBootTag(volume+tagFile) == expected && !slices.Contains(tagged, number) {
			tagged = append(tagged, number)
		}
	}
	return tagged
}

// readSectors reads whole sectors at a sector-aligned offset.
func readSectors(h syscall.Handle, offset int64, length int) ([]byte, error) {
	buffer := make([]byte, length)
	overlapped := syscall.Overlapped{Offset: uint32(offset), OffsetHigh: uint32(offset >> 32)}
	var read uint32
	if err := syscall.ReadFile(h, buffer, &read, &overlapped); err != nil {
		return nil, fmt.Errorf("read at byte %d failed: %w", offset, err)
	}
	if int(read) != length {
		return nil, fmt.Errorf("short read at byte %d", offset)
	}
	return buffer, nil
}

// ScanBitLocker detects BitLocker and other disk encryption without mounting anything:
// Windows reports the partition layout, and the first sector of each partition (and, on MBR
// disks, the boot track) is read through a read-only handle.
func ScanBitLocker(d Disk) BitLocker {
	unknown := func(detail string) BitLocker { return BitLocker{"Unknown", detail, "Unknown"} }
	if d.NoMedia || !d.Known() {
		return unknown("The disk could not be inspected.")
	}
	h, err := openDisk(d.Number, false)
	if err != nil {
		return unknown("Scan failed: " + err.Error())
	}
	defer syscall.CloseHandle(h)
	if current, err := inspect(h, d.Number); err != nil || Same(d, current) != nil {
		return unknown("Scan failed: the disk changed or could not be inspected.")
	}
	sector := max(512, d.SectorSize)
	layout, err := driveLayout(h)
	if err != nil {
		return unknown("Scan failed: " + err.Error())
	}
	partitions, isMBR, err := parseLayout(layout)
	if err != nil {
		return unknown("Scan failed: " + err.Error())
	}
	if len(partitions) == 0 {
		// A disk formatted without a partition table keeps its volume boot sector at LBA 0.
		first, err := readSectors(h, 0, sector)
		if err != nil {
			return unknown("Scan failed: " + err.Error())
		}
		switch kind, name := classify(first); kind {
		case bitLocker:
			return BitLocker{"Yes", "Whole disk: BitLocker", "BitLocker"}
		case encrypted:
			return BitLocker{"No", "Whole disk: " + name, name}
		case possiblyEncrypted:
			return BitLocker{"No", "No partitions; " + name, "Possibly encrypted"}
		case plain:
			return BitLocker{"No", "No partitions; " + name + " volume at LBA 0.", "None"}
		default:
			return BitLocker{"No", "No partitions; no volume found.", "None"}
		}
	}
	var lines, found []string
	bitLockerFound, possible, failed := false, false, false
	if isMBR {
		// Whole-disk encryption that replaces the boot code keeps its loader before the first partition.
		if track, err := readSectors(h, 0, 63*512/sector*sector); err == nil {
			if loader := bootLoaderEncryption(track); loader != "" {
				found = append(found, loader)
				lines = append(lines, "Boot track: "+loader)
			}
		}
	}
	for _, p := range partitions {
		first, err := readSectors(h, p.offset, sector)
		if err != nil {
			failed = true
			lines = append(lines, fmt.Sprintf("Partition %d: unreadable (%s)", p.number, describeError(err)))
			continue
		}
		kind, name := classifyPartition(p, first)
		switch kind {
		case bitLocker:
			bitLockerFound = true
			if !slices.Contains(found, name) {
				found = append(found, name)
			}
		case encrypted:
			if !slices.Contains(found, name) {
				found = append(found, name)
			}
		case possiblyEncrypted:
			possible = true
		}
		lines = append(lines, fmt.Sprintf("Partition %d: %s", p.number, name))
	}
	// Every BitLocker volume carries its signature in its first sector, so none means no BitLocker.
	status := "No"
	if bitLockerFound {
		status = "Yes"
	} else if failed {
		status = "Unknown"
	}
	return BitLocker{status, strings.Join(lines, "\n"), encryptionSummary(found, possible, failed)}
}

// ExecutableDir is the folder holding this program (X:\Tools\GeckoFE in the image).
func ExecutableDir() string {
	self, err := os.Executable()
	if err != nil {
		return "."
	}
	return filepath.Dir(self)
}
