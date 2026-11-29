package bitlocker

import (
	"bytes"
	"crypto/sha256"
	"encoding/binary"
	"encoding/hex"
	"errors"
	"fmt"
	"hash/crc32"
	"io"
	"sort"
)

var little = binary.LittleEndian

type entry struct {
	kind, value uint16
	body        []byte
}

func entries(p []byte) ([]entry, error) {
	var out []entry
	for len(p) > 0 {
		if len(p) < 8 {
			return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: truncated metadata entry header.)")
		}
		size := int(little.Uint16(p))
		if size < 8 || size > len(p) {
			return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: metadata entry length is outside its container.)")
		}
		version := little.Uint16(p[6:])
		opaqueSurfaceEntry := version == 5 && size == 638 &&
			little.Uint16(p[2:]) == 0x001e && little.Uint16(p[4:]) == 0x001d
		if version != 1 && version != 3 && !opaqueSurfaceEntry {
			return nil, fmt.Errorf("This partition's BitLocker information uses a newer format GeckoFE has not been qualified for, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and save GeckoFE.log for the maintainer. (Detail: unsupported metadata entry version %d, entry type 0x%04x, value type 0x%04x, %d bytes.)", version, little.Uint16(p[2:]), little.Uint16(p[4:]), size)
		}
		out = append(out, entry{little.Uint16(p[2:]), little.Uint16(p[4:]), p[8:size]})
		p = p[size:]
	}
	return out, nil
}

type region struct{ start, size int64 }

// Volume describes a stable version-2 BitLocker volume.
type Volume struct {
	Size          int64    `json:"size"`
	SectorSize    int      `json:"sectorSize"`
	Method        uint16   `json:"method"`
	UsedSpaceOnly bool     `json:"usedSpaceOnly,omitempty"`
	Fingerprint   string   `json:"fingerprint"`
	Protectors    []uint16 `json:"protectors"`
	backup        region
	metadata      []region
	eowMaps       []eowMap
	items         []entry
	source        io.ReaderAt
}

func readAt(r io.ReaderAt, at int64, size int) ([]byte, error) {
	p := make([]byte, size)
	if _, err := r.ReadAt(p, at); err != nil {
		clear(p)
		return nil, fmt.Errorf("read BitLocker metadata at byte %d: %w", at, err)
	}
	return p, nil
}

func within(at, n, size int64) bool { return at >= 0 && n > 0 && at <= size-n }

// Open validates all three metadata copies and their CRCs before using any keys.
// The reader's offset zero must be the partition start, not the physical disk start.
func Open(r io.ReaderAt, partitionSize int64) (*Volume, error) {
	if partitionSize < 512 {
		return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: invalid BitLocker partition size.)")
	}
	boot, err := readAt(r, 0, 512)
	if err != nil {
		return nil, err
	}
	if string(boot[3:11]) != "-FVE-FS-" || boot[510] != 0x55 || boot[511] != 0xaa {
		return nil, errors.New("This partition does not start with a BitLocker header GeckoFE recognises (possibly a Windows Vista-era BitLocker volume), so it was not unlocked. Acquire the physical disk with Disk Imager instead. (Detail: not a supported BitLocker volume boot record.)")
	}
	standard := []byte{0x3b, 0xd6, 0x67, 0x49, 0x29, 0x2e, 0xd8, 0x4a, 0x83, 0x99, 0xf6, 0xa3, 0x39, 0xe3, 0xd0, 0x01}
	usedSpaceOnly := []byte{0x3b, 0x4d, 0xa8, 0x92, 0x80, 0xdd, 0x0e, 0x4d, 0x9e, 0x4e, 0xb1, 0xe3, 0x28, 0x4e, 0xae, 0xd8}
	isUsedSpaceOnly := bytes.Equal(boot[160:176], usedSpaceOnly)
	if !bytes.Equal(boot[160:176], standard) && !isUsedSpaceOnly {
		return nil, errors.New("This partition's BitLocker type is not one GeckoFE has been qualified for, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and save GeckoFE.log for the maintainer. (Detail: unrecognised BitLocker identifier in the volume boot record.)")
	}
	sector := int(little.Uint16(boot[11:]))
	if (sector != 512 && sector != 4096) || partitionSize%int64(sector) != 0 {
		return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: invalid BitLocker sector geometry.)")
	}
	v := &Volume{Size: partitionSize, SectorSize: sector, UsedSpaceOnly: isUsedSpaceOnly, source: r}
	var selected []byte
	digest := sha256.New()
	digest.Write(boot)
	for i := 0; i < 3; i++ {
		at := int64(little.Uint64(boot[176+i*8:]))
		if !within(at, 64, partitionSize) || at%int64(sector) != 0 {
			return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: metadata block is outside the partition or unaligned.)")
		}
		for _, previous := range v.metadata {
			if previous.start == at {
				return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: duplicate metadata block offsets.)")
			}
		}
		header, err := readAt(r, at, 64)
		if err != nil {
			return nil, err
		}
		if string(header[:8]) != "-FVE-FS-" || little.Uint16(header[10:]) != 2 {
			return nil, errors.New("This partition's BitLocker information uses a format GeckoFE has not been qualified for, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and save GeckoFE.log for the maintainer. (Detail: unsupported metadata block signature or version.)")
		}
		if little.Uint16(header[12:]) != 4 || little.Uint16(header[14:]) != 4 ||
			int64(little.Uint64(header[16:])) != partitionSize {
			return nil, errors.New("BitLocker encryption or decryption on this partition has not finished, so it cannot be unlocked. Acquire the physical disk with Disk Imager instead, and record the encryption state in your notes. (Detail: metadata block state is not fully encrypted and stable.)")
		}
		blockSize := int(little.Uint16(header[8:])) * 16
		if blockSize < 112 || blockSize > 1<<20 || !within(at, int64(blockSize+8), partitionSize) {
			return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: invalid metadata block size.)")
		}
		block, err := readAt(r, at, blockSize+8)
		if err != nil {
			return nil, err
		}
		if little.Uint16(block[blockSize+2:]) != 2 ||
			crc32.ChecksumIEEE(block[:blockSize]) != little.Uint32(block[blockSize+4:]) {
			return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: metadata block validation version or CRC mismatch.)")
		}
		reserved := int64(blockSize) + int64(little.Uint16(block[blockSize:]))
		if reserved < int64(blockSize+8) || reserved%int64(sector) != 0 || !within(at, reserved, partitionSize) {
			return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: invalid metadata reservation.)")
		}
		dataSize := int(little.Uint32(block[64:]))
		if dataSize < 48 || dataSize > blockSize-64 || little.Uint32(block[68:]) != 1 ||
			little.Uint32(block[72:]) != 48 || little.Uint32(block[76:]) != uint32(dataSize) {
			return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: invalid metadata dataset header.)")
		}
		method := little.Uint16(block[100:])
		switch method {
		case AESCBC128, AESCBC256, AESXTS128, AESXTS256:
		default:
			return nil, errors.New("This partition uses an older BitLocker encryption method (Elephant Diffuser or earlier), which GeckoFE does not support, so it was not unlocked. Acquire the physical disk with Disk Imager instead. (Detail: unsupported encryption method.)")
		}
		backup := region{int64(little.Uint64(header[56:])), int64(little.Uint32(header[28:])) * int64(sector)}
		if !within(backup.start, backup.size, partitionSize) || backup.start < backup.size || backup.size > 16<<20 || backup.start%int64(sector) != 0 {
			return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: invalid relocated volume-header range.)")
		}
		data := block[64 : 64+dataSize]
		if i == 0 {
			v.Method, v.backup = method, backup
			selected = append([]byte(nil), data...)
			v.items, err = entries(selected[48:])
			if err != nil {
				return nil, err
			}
		} else if v.Method != method || v.backup != backup || !bytes.Equal(selected, data) {
			return nil, errors.New("The three copies of this partition's BitLocker information do not match, so GeckoFE will not choose between them and it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: metadata copies disagree.)")
		}
		v.metadata = append(v.metadata, region{at, reserved})
		digest.Write(block)
	}
	for _, e := range v.items {
		if e.value == 8 {
			if len(e.body) < 28 {
				return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: truncated VMK protector.)")
			}
			v.Protectors = append(v.Protectors, little.Uint16(e.body[26:]))
		}
		if e.value == 15 {
			if len(e.body) < 16 || int64(little.Uint64(e.body)) != v.backup.start ||
				int64(little.Uint64(e.body[8:])) != v.backup.size {
				return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: volume-header descriptors disagree with block header.)")
			}
		}
	}
	for _, area := range v.metadata {
		if area.start < v.backup.size {
			return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: metadata overlaps original volume header.)")
		}
		if overlap(area, v.backup) {
			return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: metadata overlaps relocated volume header.)")
		}
		for _, other := range v.metadata {
			if area.start != other.start && overlap(area, other) {
				return nil, errors.New("This partition's BitLocker information is damaged or inconsistent, so it was not unlocked. Acquire the physical disk with Disk Imager instead, and record this in your notes. (Detail: overlapping metadata reservations.)")
			}
		}
	}
	if v.UsedSpaceOnly {
		if err := parseUsedSpaceEOW(r, boot, v, digest); err != nil {
			return nil, fmt.Errorf("This used-space-only BitLocker layout could not be safely validated, so it was not unlocked. Acquire the physical disk with Disk Imager instead. (Detail: %w.)", err)
		}
	}
	sort.Slice(v.metadata, func(i, j int) bool { return v.metadata[i].start < v.metadata[j].start })
	for i := range v.metadata {
		if i > 0 && overlap(v.metadata[i-1], v.metadata[i]) {
			return nil, errors.New("BitLocker metadata reservations overlap")
		}
		if v.metadata[i].start < v.backup.start+v.backup.size && v.backup.start < v.metadata[i].start+v.metadata[i].size {
			return nil, errors.New("BitLocker metadata overlaps relocated volume header")
		}
	}
	v.Fingerprint = hex.EncodeToString(digest.Sum(nil))
	return v, nil
}

func overlap(a, b region) bool { return a.start < b.start+b.size && b.start < a.start+a.size }
