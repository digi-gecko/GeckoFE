// Package disk is GeckoFE's single implementation of physical-disk access: inventory and
// identity, the offline and read-only attributes, volume extents and drive letters, boot
// media identification, encryption detection, hidden areas (HPA/DCO), disk health and the
// safety check ("guard") that confirms disks are still as approved. geckodisk serves it to the
// C# tools; geckoimager and geckobitlocker use it directly.
package disk

import (
	"encoding/binary"
	"errors"
	"fmt"
	"strings"
)

// Disk is one physical disk as inspected through its \\.\PhysicalDriveN handle. Field
// names are the JSON the C# tools read.
type Disk struct {
	Number int
	Model  string
	Serial string
	Bus    string
	// Identity is a hash of the device-ID descriptor, or of model and serial when the
	// device has no descriptor.
	Identity string
	// Error says why inspection failed; empty when the disk was inspected successfully.
	Error      string
	Size       int64
	SectorSize int
	Offline    *bool
	ReadOnly   *bool
	// NoMedia marks a card reader or similar device with no medium inserted.
	NoMedia bool
	// Volumes are the drive roots of volumes with extents on this disk.
	Volumes []string
}

// Known reports whether the disk was fully inspected.
func (d Disk) Known() bool {
	return d.Error == "" && d.Identity != "" &&
		(d.NoMedia || (d.Size > 0 && d.SectorSize > 0 && d.Offline != nil && d.ReadOnly != nil))
}

// Removable reports a USB, SD or MMC bus.
func (d Disk) Removable() bool { return d.Bus == "USB" || d.Bus == "SD" || d.Bus == "MMC" }

func (d Disk) describe() string {
	serial := d.Serial
	if serial == "" {
		serial = "unavailable"
	}
	return fmt.Sprintf("Disk %d | %s | serial %s | %s", d.Number, d.Model, serial, d.Identity)
}

// Same fails unless actual is the same physical device as expected.
func Same(expected, actual Disk) error {
	if !actual.Known() || expected.Identity == "" || expected.Number != actual.Number ||
		expected.Identity != actual.Identity || expected.Size != actual.Size || expected.SectorSize != actual.SectorSize {
		return fmt.Errorf("disk identity or status changed. Refresh and check the device: %s", expected.describe())
	}
	return nil
}

// Access is the state an approved disk must keep.
type Access string

const (
	AnyAccess       Access = "any"               // the boot disk, an empty reader, or a disk whose role allows either state
	ReadOnly        Access = "read-only"         // evidence: read-only, online or offline
	Protected       Access = "protected"         // unassigned: offline and read-only
	MountedReadOnly Access = "mounted-read-only" // mounted for viewing: online and read-only
	Writable        Access = "writable"          // destination: online and writable
	BootMedia       Access = "boot"              // the boot disk: any state, and it may be removed
)

// Expectation is one approved disk and the access it must keep.
type Expectation struct {
	Disk   Disk
	Access Access
}

// Verify is the guard: it fails unless current holds exactly the expected disks, each
// the same device, in the access approved for it. The one exception is boot media
// (BootMedia access), which may be removed: WinPE runs from RAM, and the boot disk is
// never a source or destination. Any other disk appearing or disappearing fails.
func Verify(current []Disk, expected []Expectation) error {
	if change := inventoryChange(current, expected); change != "" {
		return fmt.Errorf("a disk was connected or disconnected: %s. Press Refresh in Disk Tool, check the disks, then try again", change)
	}
	for _, e := range expected {
		var actual *Disk
		for i := range current {
			if current[i].Number == e.Disk.Number {
				actual = &current[i]
			}
		}
		if actual == nil {
			continue // removed boot media; inventoryChange rejects any other absence
		}
		if err := Same(e.Disk, *actual); err != nil {
			return err
		}
		if actual.NoMedia {
			continue
		}
		readOnly, offline := *actual.ReadOnly, *actual.Offline
		switch e.Access {
		case AnyAccess, BootMedia:
		case ReadOnly, Protected, MountedReadOnly:
			if !readOnly {
				return fmt.Errorf("disk %d: read-only protection was removed. Refresh to restore it", e.Disk.Number)
			}
			if e.Access == Protected && !offline {
				return fmt.Errorf("disk %d: went online unexpectedly. Refresh to restore it", e.Disk.Number)
			}
			if e.Access == MountedReadOnly && offline {
				return fmt.Errorf("disk %d: went offline unexpectedly. Refresh before continuing", e.Disk.Number)
			}
		case Writable:
			if readOnly || offline {
				return fmt.Errorf("disk %d: the output disk is no longer writable and online. Refresh and confirm its state", e.Disk.Number)
			}
		default:
			return fmt.Errorf("disk %d: unknown access %q", e.Disk.Number, e.Access)
		}
	}
	return nil
}

// VerifyAllowingArrivals is Verify for a vendor tool's session (FTK Imager): a disk connected
// meanwhile is accepted while it stays offline and read-only, as Windows' SAN policy brings
// it in, so connecting a destination need not close the tool. Every approved disk is checked
// exactly as Verify does; one that disappears, or a new disk online or writable, still fails.
func VerifyAllowingArrivals(current []Disk, expected []Expectation) error {
	approved := map[int]bool{}
	for _, e := range expected {
		approved[e.Disk.Number] = true
	}
	var known []Disk
	for _, d := range current {
		if approved[d.Number] {
			known = append(known, d)
			continue
		}
		if !d.Known() {
			return fmt.Errorf("disk %d %s was connected and its state could not be read. Refresh before continuing", d.Number, describe(d.Model, d.Serial))
		}
		if !d.NoMedia && (!*d.ReadOnly || !*d.Offline) {
			return fmt.Errorf("disk %d %s was connected and is not offline and read-only. Refresh before continuing", d.Number, describe(d.Model, d.Serial))
		}
	}
	return Verify(known, expected)
}

// inventoryChange names the disks that appeared or disappeared ("" when none did, removed boot
// media excepted), so a safety stop says which device was connected or dropped.
func inventoryChange(current []Disk, expected []Expectation) string {
	approved := map[int]bool{}
	for _, e := range expected {
		approved[e.Disk.Number] = true
	}
	present := map[int]bool{}
	var changes []string
	for _, d := range current {
		present[d.Number] = true
		if !approved[d.Number] {
			changes = append(changes, fmt.Sprintf("disk %d %s was connected", d.Number, describe(d.Model, d.Serial)))
		}
	}
	for _, e := range expected {
		if !present[e.Disk.Number] && e.Access != BootMedia {
			changes = append(changes, fmt.Sprintf("disk %d %s was disconnected", e.Disk.Number, describe(e.Disk.Model, e.Disk.Serial)))
		}
	}
	return strings.Join(changes, "; ")
}

func describe(model, serial string) string {
	if model == "" {
		model = "unknown model"
	}
	if serial == "" {
		return "(" + model + ")"
	}
	return "(" + model + ", serial " + serial + ")"
}

// busNames are STORAGE_BUS_TYPE names, indexed by value.
var busNames = []string{"Unknown", "SCSI", "ATAPI", "ATA", "IEEE1394", "SSA", "Fibre", "USB", "RAID", "iSCSI",
	"SAS", "SATA", "SD", "MMC", "Virtual", "FileBackedVirtual", "Spaces", "NVMe", "SCM", "UFS"}

func busName(value uint32) string {
	if int(value) < len(busNames) {
		return busNames[value]
	}
	return fmt.Sprintf("Bus %d", value)
}

// descriptorText reads the NUL-terminated ASCII string whose offset is stored at field
// in a STORAGE_DEVICE_DESCRIPTOR.
func descriptorText(descriptor []byte, field int) (string, error) {
	start := binary.LittleEndian.Uint32(descriptor[field:])
	if start == 0 || start == ^uint32(0) {
		return "", nil
	}
	if start < 36 || int(start) >= len(descriptor) {
		return "", errors.New("invalid device string offset")
	}
	end := int(start)
	for end < len(descriptor) && descriptor[end] != 0 {
		end++
	}
	if end == len(descriptor) {
		return "", errors.New("unterminated device string")
	}
	return printable(strings.TrimSpace(string(descriptor[start:end]))), nil
}

// printable keeps printable ASCII and writes any other byte as \xNN, so a device string with
// control or invalid bytes (seen in some USB serials) stays exact but displays and logs cleanly.
func printable(s string) string {
	var b strings.Builder
	for i := 0; i < len(s); i++ {
		if c := s[i]; c >= 0x20 && c < 0x7f {
			b.WriteByte(c)
		} else {
			fmt.Fprintf(&b, `\x%02X`, c)
		}
	}
	return b.String()
}

// DISK_ATTRIBUTE_* flags.
const (
	attributeOffline  = 0x1
	attributeReadOnly = 0x2
)

// decodeAttributes reads GET_DISK_ATTRIBUTES.
func decodeAttributes(p []byte) (offline, readOnly bool, err error) {
	if len(p) < 16 || binary.LittleEndian.Uint32(p) != 16 {
		return false, false, errors.New("unknown disk attributes")
	}
	flags := binary.LittleEndian.Uint64(p[8:])
	return flags&attributeOffline != 0, flags&attributeReadOnly != 0, nil
}

// attributeRequest builds SET_DISK_ATTRIBUTES; a nil value leaves that attribute unchanged.
func attributeRequest(offline, readOnly *bool) []byte {
	p := make([]byte, 40)
	binary.LittleEndian.PutUint32(p, 40)
	var values, mask uint64
	if offline != nil {
		mask |= attributeOffline
		if *offline {
			values |= attributeOffline
		}
	}
	if readOnly != nil {
		mask |= attributeReadOnly
		if *readOnly {
			values |= attributeReadOnly
		}
	}
	binary.LittleEndian.PutUint64(p[8:], values)
	binary.LittleEndian.PutUint64(p[16:], mask)
	return p
}

var basicDataPartition = guidBytes(0xebd0a0a2, 0xb9e5, 0x4433, [8]byte{0x87, 0xc0, 0x68, 0xb6, 0xb7, 0x26, 0x99, 0xc7})

// excludedGPTAttributes: platform required, hidden, no drive letter.
const excludedGPTAttributes = 0xC000000000000001

// gptNoDriveLetter is the GPT attribute that asks Windows not to give a basic data partition a
// letter. Some factory images set it on C: (the ASUS TUF F17 FX706HM, 2026-11-20), so a read-only
// mount ignores it: the disk stays read-only, and a letter writes nothing to it.
const gptNoDriveLetter = 0x8000000000000000

// isDataPartition reports whether PARTITION_INFORMATION_EX describes an ordinary,
// visible data partition that may be given a drive letter.
func isDataPartition(p []byte) (bool, error) {
	reason, err := dataPartitionExclusion(p, 0)
	return err == nil && reason == "", err
}

// gptAttributes are the GPT attribute bits in PARTITION_INFORMATION_EX, or 0 for an MBR partition.
func gptAttributes(p []byte) uint64 {
	if len(p) < 72 || binary.LittleEndian.Uint32(p) != 1 {
		return 0
	}
	return binary.LittleEndian.Uint64(p[64:])
}

// Partition types named in the reason a partition gets no drive letter.
var (
	efiSystemPartition = guidBytes(0xc12a7328, 0xf81f, 0x11d2, [8]byte{0xba, 0x4b, 0x00, 0xa0, 0xc9, 0x3e, 0xc9, 0x3b})
	recoveryPartition  = guidBytes(0xde94bba4, 0x06d1, 0x4d40, [8]byte{0xa1, 0x6a, 0xbf, 0xd5, 0x01, 0x79, 0xd6, 0xac})
)

// dataPartitionExclusion is why PARTITION_INFORMATION_EX does not describe an ordinary, visible
// data partition that may be given a drive letter, naming the partition, its type and attributes;
// "" if it does. GPT attribute bits in ignore do not exclude a partition.
func dataPartitionExclusion(p []byte, ignore uint64) (string, error) {
	if len(p) < 32 {
		return "", errors.New("unknown partition information")
	}
	number := binary.LittleEndian.Uint32(p[24:])
	if p[29] != 0 {
		return fmt.Sprintf("partition %d is marked as a service partition.", number), nil
	}
	switch binary.LittleEndian.Uint32(p) {
	case 0: // MBR: NTFS/exFAT (0x07) and FAT32 (0x0B, 0x0C)
		if len(p) < 36 {
			return "", errors.New("truncated MBR partition information")
		}
		if p[32] == 0x07 || p[32] == 0x0B || p[32] == 0x0C {
			return "", nil
		}
		return fmt.Sprintf("partition %d is MBR type 0x%02X, not a data partition type (0x07, 0x0B or 0x0C).", number, p[32]), nil
	case 1: // GPT
		if len(p) < 72 {
			return "", errors.New("truncated GPT partition information")
		}
		kind := [16]byte(p[32:48])
		attributes := binary.LittleEndian.Uint64(p[64:])
		switch {
		case kind == efiSystemPartition:
			return fmt.Sprintf("partition %d is the EFI system partition.", number), nil
		case kind == recoveryPartition:
			return fmt.Sprintf("partition %d is a recovery partition.", number), nil
		case kind != basicDataPartition:
			return fmt.Sprintf("partition %d is GPT type %s, not basic data.", number, guidString(kind)), nil
		case attributes&excludedGPTAttributes&^ignore != 0:
			var set []string
			for _, a := range []struct {
				bit  uint64
				name string
			}{{0x1, "platform required"}, {0x4000000000000000, "hidden"}, {0x8000000000000000, "no drive letter"}} {
				if attributes&a.bit != 0 {
					set = append(set, a.name)
				}
			}
			return fmt.Sprintf("partition %d is basic data but its GPT attributes 0x%016X say %s.", number, attributes, strings.Join(set, ", ")), nil
		}
		return "", nil
	default:
		return fmt.Sprintf("partition %d has an unknown partition style.", number), nil
	}
}

// guidString formats a GUID held in its little-endian in-memory layout.
func guidString(g [16]byte) string {
	return fmt.Sprintf("%08X-%04X-%04X-%X-%X", binary.LittleEndian.Uint32(g[0:]), binary.LittleEndian.Uint16(g[4:]), binary.LittleEndian.Uint16(g[6:]), g[8:10], g[10:])
}

// guidBytes is a GUID in its little-endian in-memory layout.
func guidBytes(a uint32, b, c uint16, d [8]byte) [16]byte {
	var g [16]byte
	binary.LittleEndian.PutUint32(g[0:], a)
	binary.LittleEndian.PutUint16(g[4:], b)
	binary.LittleEndian.PutUint16(g[6:], c)
	copy(g[8:], d[:])
	return g
}

func boolPtr(v bool) *bool { return &v }
