package imager

import (
	"context"
	"errors"
	"fmt"
	"io"
	"io/fs"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"sync"
	"syscall"
	"unsafe"

	"geckofe/disk"
)

const (
	errorCRC            = syscall.Errno(23)
	errorSectorNotFound = syscall.Errno(27)
	errorReadFault      = syscall.Errno(30)

	fileFlagNoBuffering    = 0x20000000
	fileFlagSequentialScan = 0x08000000
)

var kernel = syscall.NewLazyDLL("kernel32.dll")
var volumeInfo = kernel.NewProc("GetVolumeInformationW")
var freeSpace = kernel.NewProc("GetDiskFreeSpaceExW")
var diskGeometry = kernel.NewProc("GetDiskFreeSpaceW")

func rejectReparse(path string) error {
	p, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return err
	}
	attrs, err := syscall.GetFileAttributes(p)
	if err != nil {
		return err
	}
	if attrs&syscall.FILE_ATTRIBUTE_REPARSE_POINT != 0 {
		return fmt.Errorf("reparse-point output ancestor: %s", path)
	}
	return nil
}

func openReadHandle(path string) (*os.File, error) {
	p, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return nil, err
	}
	h, err := syscall.CreateFile(p, syscall.GENERIC_READ, syscall.FILE_SHARE_READ|syscall.FILE_SHARE_WRITE, nil, syscall.OPEN_EXISTING, 0, 0)
	if err != nil {
		return nil, err
	}
	return os.NewFile(uintptr(h), path), nil
}

// approved is the identity a request names, in the form disk.Same compares.
func approved(d Device) disk.Disk {
	return disk.Disk{Number: d.Number, Identity: d.Identity, Model: d.Model, Serial: d.Serial, Size: d.Size, SectorSize: int(d.SectorSize)}
}

// CheckSource asks the source disk about hidden areas (HPA/DCO) and its health, for the report.
// It uses the source's full inventory record (its bus decides NVMe or ATA); the ATA commands
// it sends only read, through their own handle, and confirm the disk is the approved one.
func CheckSource(q Request) *SourceChecks {
	for _, e := range q.Inventory {
		if e.Disk.Number != q.Source.Number {
			continue
		}
		hidden := disk.CheckHiddenAreas(e.Disk)
		health := disk.CheckHealth(e.Disk)
		return &SourceChecks{HiddenAreas: hidden.Text, HiddenFound: hidden.HPA || hidden.DCO, Health: health.Status, HealthDetails: health.Details}
	}
	return &SourceChecks{HiddenAreas: "Not checked: the source is not in the approved inventory", Health: "Unavailable"}
}

func safetyStop(err error) error {
	if err == nil {
		return nil
	}
	return fmt.Errorf("%w: %w", ErrSafetyStop, err)
}

// OpenPhysical opens evidence with GENERIC_READ only and returns the guards that keep
// checking, in this process, that every disk is still exactly as Disk Tool
// approved: the request's inventory, the source's read-only protection through both the
// open handle and a fresh one, and the destination volume's mapping. The C# controller
// adds its Disk Tool lease check to each guard request.
func OpenPhysical(q Request) (*os.File, Guards, error) {
	sourcePath := physicalDrivePath(q.Source.Number)
	if q.SourcePath != sourcePath || q.Source.Number < 0 || q.Destination.Number < 0 || q.BootDisk < 0 ||
		q.Source.Number == q.Destination.Number || q.Source.Number == q.BootDisk || q.Destination.Number == q.BootDisk {
		return nil, Guards{}, fmt.Errorf("invalid source/destination/boot disk roles")
	}
	if len(q.Inventory) == 0 {
		return nil, Guards{}, fmt.Errorf("physical acquisition requires the approved disk inventory")
	}
	root := filepath.VolumeName(q.OutputRoot)
	if len(root) != 2 || root[1] != ':' || strings.HasPrefix(q.OutputRoot, `\\`) {
		return nil, Guards{}, fmt.Errorf("physical acquisition requires a local drive-letter output")
	}
	f, err := openReadHandle(sourcePath)
	if err != nil {
		return nil, Guards{}, err
	}
	checkSource := func() error {
		for _, inspect := range []func() (disk.Disk, error){
			func() (disk.Disk, error) { return disk.InspectOpen(f, q.Source.Number) },
			func() (disk.Disk, error) { return disk.Get(q.Source.Number) }, // detects a replaced device
		} {
			actual, err := inspect()
			if err != nil {
				return err
			}
			if err := disk.Same(approved(q.Source), actual); err != nil {
				return err
			}
			if !*actual.ReadOnly {
				return fmt.Errorf("source read-only protection was removed")
			}
		}
		return nil
	}
	checkDestination := func() error {
		actual, err := disk.Get(q.Destination.Number)
		if err != nil {
			return err
		}
		if err := disk.Same(approved(q.Destination), actual); err != nil {
			return err
		}
		if *actual.ReadOnly || *actual.Offline {
			return fmt.Errorf("destination is not writable and online")
		}
		extents, err := disk.Extents(root + `\`)
		if err != nil {
			return err
		}
		if len(extents) != 1 || extents[0] != q.Destination.Number {
			return fmt.Errorf("output volume is not exclusively on designated destination")
		}
		return noLinks(q.OutputRoot)
	}
	checkInventory := func() error {
		current, err := disk.List()
		if err != nil {
			return err
		}
		return disk.Verify(current, q.Inventory)
	}
	guards := Guards{
		Check: func(ctx context.Context) error {
			if err := ctx.Err(); err != nil {
				return err
			}
			if err := checkSource(); err != nil {
				return safetyStop(err)
			}
			if err := checkDestination(); err != nil {
				return safetyStop(err)
			}
			return safetyStop(checkInventory())
		},
		Final: func(ctx context.Context) error {
			if err := ctx.Err(); err != nil {
				return err
			}
			return safetyStop(checkDestination())
		},
	}
	if err := guards.Check(context.Background()); err != nil {
		return nil, Guards{}, errors.Join(err, f.Close())
	}
	// NTFS/exFAT and conservative worst-case space preflight.
	rootp, _ := syscall.UTF16PtrFromString(root + `\`)
	fs := make([]uint16, 32)
	ok, _, callErr := volumeInfo.Call(uintptr(unsafe.Pointer(rootp)), 0, 0, 0, 0, 0, uintptr(unsafe.Pointer(&fs[0])), uintptr(len(fs)))
	if ok == 0 {
		return nil, Guards{}, errors.Join(fmt.Errorf("filesystem query: %w", callErr), f.Close())
	}
	format := syscall.UTF16ToString(fs)
	if format != "NTFS" && format != "exFAT" {
		return nil, Guards{}, errors.Join(fmt.Errorf("NTFS or exFAT destination required"), f.Close())
	}
	var available uint64
	ok, _, callErr = freeSpace.Call(uintptr(unsafe.Pointer(rootp)), uintptr(unsafe.Pointer(&available)), 0, 0)
	if q.StreamSize() <= 0 || q.StreamSize() > q.Source.Size {
		return nil, Guards{}, errors.Join(fmt.Errorf("invalid acquisition stream size"), f.Close())
	}
	required := uint64(q.StreamSize()) + uint64(q.StreamSize())/100 + 64<<20
	if ok == 0 {
		return nil, Guards{}, errors.Join(fmt.Errorf("free-space query: %w", callErr), f.Close())
	}
	if available < required {
		return nil, Guards{}, errors.Join(fmt.Errorf("insufficient destination space: need %d bytes", required), f.Close())
	}
	return f, guards, nil
}

// IsSourceGone reports whether a read failed because the disk itself went away (unplugged, or a
// USB device that lost power), rather than because of the data on it.
func IsSourceGone(err error) bool {
	// ERROR_BAD_UNIT, ERROR_DEV_NOT_EXIST, ERROR_NO_SUCH_DEVICE (seen when a USB stick was pulled out
	// mid-acquisition) and ERROR_DEVICE_NOT_CONNECTED.
	for _, code := range []syscall.Errno{20, 55, 433, 1167} {
		if errors.Is(err, code) {
			return true
		}
	}
	return false
}

// IsMediaReadError admits only errors that report an unreadable sector. It
// deliberately excludes ERROR_IO_DEVICE (1117), disconnects, invalid handles,
// permissions and EOF: USB bridges report resets and surprise removal as 1117,
// and those must stop the acquisition rather than fabricate zeros.
func IsMediaReadError(err error) bool {
	return errors.Is(err, errorCRC) || errors.Is(err, errorSectorNotFound) || errors.Is(err, errorReadFault)
}

// uncachedFile reads with FILE_FLAG_NO_BUFFERING, so every read is served by
// the storage device rather than the Windows file cache. (A drive's own
// internal cache is outside the operating system's control.)
//
// Small reads are served from a few read-ahead windows, each filled by one device
// read: decoding an E01 reads every 32 KiB chunk's table entry and data separately,
// often a few hundred bytes each, and issuing each as its own uncached read made
// read-back several times slower than acquisition.
type uncachedFile struct {
	f     *os.File
	align int

	mu      sync.Mutex
	windows []readWindow // most recently used first
}

// readWindow is one cached span of the file; data is shorter than windowSize at the end of the file.
type readWindow struct {
	off  int64
	data []byte
}

const (
	windowSize  = 4 << 20
	windowCount = 4 // table and data regions are read alternately, by several decoders
)

// alignment is the size that ReadAt offsets, lengths and buffer addresses must be multiples of;
// the final read may extend past the end of the file.
func (u *uncachedFile) alignment() int             { return u.align }
func (u *uncachedFile) Stat() (fs.FileInfo, error) { return u.f.Stat() }
func (u *uncachedFile) Close() error               { return u.f.Close() }

// volumeSectorSize returns the read alignment for the volume holding path:
// its sector size, but at least 4096 bytes so buffers also suit 4Kn devices.
func volumeSectorSize(path string) (int, error) {
	absolute, err := filepath.Abs(path)
	if err != nil {
		return 0, err
	}
	root, err := syscall.UTF16PtrFromString(filepath.VolumeName(absolute) + `\`)
	if err != nil {
		return 0, err
	}
	var sectorsPerCluster, bytesPerSector, freeClusters, totalClusters uint32
	ok, _, callErr := diskGeometry.Call(uintptr(unsafe.Pointer(root)), uintptr(unsafe.Pointer(&sectorsPerCluster)),
		uintptr(unsafe.Pointer(&bytesPerSector)), uintptr(unsafe.Pointer(&freeClusters)), uintptr(unsafe.Pointer(&totalClusters)))
	if ok == 0 {
		return 0, fmt.Errorf("volume sector size query: %w", callErr)
	}
	if bytesPerSector == 0 || bytesPerSector&(bytesPerSector-1) != 0 {
		return 0, fmt.Errorf("unsupported volume sector size %d", bytesPerSector)
	}
	return max(4096, int(bytesPerSector)), nil
}

func openUncached(path string) (*uncachedFile, error) {
	align, err := volumeSectorSize(path)
	if err != nil {
		return nil, err
	}
	p, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return nil, err
	}
	h, err := syscall.CreateFile(p, syscall.GENERIC_READ, syscall.FILE_SHARE_READ, nil, syscall.OPEN_EXISTING,
		fileFlagNoBuffering|fileFlagSequentialScan, 0)
	if err != nil {
		return nil, fmt.Errorf("open %s for uncached read-back: %w", path, err)
	}
	return &uncachedFile{f: os.NewFile(uintptr(h), path), align: align}, nil
}

// ReadAt reads large aligned requests straight into p and serves others from the
// read-ahead windows. A short count is returned with io.EOF at the end of the file.
// It is safe for concurrent use.
func (u *uncachedFile) ReadAt(p []byte, off int64) (int, error) {
	if off < 0 {
		return 0, fmt.Errorf("negative read offset")
	}
	if len(p) == 0 {
		return 0, nil
	}
	a := int64(u.align)
	if len(p) >= windowSize && off%a == 0 && int64(len(p))%a == 0 && uintptr(unsafe.Pointer(&p[0]))%uintptr(a) == 0 {
		return u.read(p, off)
	}
	u.mu.Lock()
	defer u.mu.Unlock()
	n := 0
	for n < len(p) {
		w, err := u.window(off + int64(n))
		if err != nil {
			return n, err
		}
		skip := off + int64(n) - w.off
		if skip >= int64(len(w.data)) {
			return n, io.EOF
		}
		n += copy(p[n:], w.data[skip:])
	}
	return n, nil
}

// window returns the window holding offset at, reading it from the device if it
// is not cached and reusing the least recently used window's buffer. u.mu is held.
func (u *uncachedFile) window(at int64) (readWindow, error) {
	start := at - at%windowSize
	for i, w := range u.windows {
		if w.off == start {
			copy(u.windows[1:i+1], u.windows[:i])
			u.windows[0] = w
			return w, nil
		}
	}
	var buffer []byte
	if len(u.windows) == windowCount {
		buffer = u.windows[windowCount-1].data[:windowSize]
		u.windows = u.windows[:windowCount-1]
	} else {
		buffer = alignedBuffer(windowSize, u.align) // windowSize is a multiple of every supported alignment
	}
	n, err := u.read(buffer, start)
	if err != nil && !errors.Is(err, io.EOF) {
		return readWindow{}, err
	}
	w := readWindow{off: start, data: buffer[:n]}
	u.windows = append([]readWindow{w}, u.windows...)
	return w, nil
}

// read issues positional reads at aligned offsets until p is full or the end
// of the file is reached.
func (u *uncachedFile) read(p []byte, off int64) (int, error) {
	n := 0
	for n < len(p) {
		at := off + int64(n)
		requested := len(p) - n
		overlapped := syscall.Overlapped{Offset: uint32(at), OffsetHigh: uint32(at >> 32)}
		var done uint32
		err := syscall.ReadFile(syscall.Handle(u.f.Fd()), p[n:], &done, &overlapped)
		n += int(done)
		if errors.Is(err, syscall.ERROR_HANDLE_EOF) {
			return n, io.EOF
		}
		if err != nil {
			return n, err
		}
		if int(done) < requested {
			// A file read returns short only at the end of the file.
			return n, io.EOF
		}
	}
	return n, nil
}

var ntdll = syscall.NewLazyDLL("ntdll.dll")
var rtlGetVersion = ntdll.NewProc("RtlGetVersion")

// operatingSystem names the running system for the image headers, for example
// "Windows PE 10.0.26100 (arm64)". Windows PE is recognised by its MiniNT key.
func operatingSystem() string {
	var info struct {
		size, major, minor, build, platform uint32
		servicePack                         [128]uint16
	}
	info.size = uint32(unsafe.Sizeof(info))
	name := "Windows"
	if status, _, _ := rtlGetVersion.Call(uintptr(unsafe.Pointer(&info))); status != 0 {
		return name + " (" + runtime.GOARCH + ")"
	}
	var key syscall.Handle
	path, _ := syscall.UTF16PtrFromString(`SYSTEM\CurrentControlSet\Control\MiniNT`)
	if syscall.RegOpenKeyEx(syscall.HKEY_LOCAL_MACHINE, path, 0, syscall.KEY_READ, &key) == nil {
		syscall.RegCloseKey(key)
		name = "Windows PE"
	}
	return fmt.Sprintf("%s %d.%d.%d (%s)", name, info.major, info.minor, info.build, runtime.GOARCH)
}
