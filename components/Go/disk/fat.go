package disk

import (
	"encoding/binary"
	"errors"
	"fmt"
	"regexp"
	"strings"
	"unicode/utf16"
)

// readAt reads length bytes at a byte offset of the disk.
type readAt func(offset int64, length int) ([]byte, error)

// readFATFile reads a small file from the root folder of the FAT32 volume that starts at byte
// base, by its long name or its 8.3 alias, through raw reads alone. It lets the boot-media tag
// be read from a disk Windows has left offline and unmounted (SAN policy), which is how the
// GeckoFE image leaves every disk it finds.
func readFATFile(read readAt, base int64, longName, shortName string, limit int) ([]byte, error) {
	boot, err := read(base, 512)
	if err != nil {
		return nil, err
	}
	if len(boot) < 512 || string(boot[82:90]) != "FAT32   " || boot[510] != 0x55 || boot[511] != 0xAA {
		return nil, errNotFAT32
	}
	bytesPerSector := int64(binary.LittleEndian.Uint16(boot[11:]))
	sectorsPerCluster := int64(boot[13])
	reserved := int64(binary.LittleEndian.Uint16(boot[14:]))
	fats := int64(boot[16])
	fatSectors := int64(binary.LittleEndian.Uint32(boot[36:]))
	root := binary.LittleEndian.Uint32(boot[44:])
	clusterBytes := bytesPerSector * sectorsPerCluster
	if bytesPerSector < 512 || bytesPerSector > 4096 || bytesPerSector&(bytesPerSector-1) != 0 || sectorsPerCluster == 0 ||
		sectorsPerCluster&(sectorsPerCluster-1) != 0 || clusterBytes > 1<<20 || reserved == 0 || fats < 1 || fats > 2 || fatSectors == 0 || root < 2 {
		return nil, errors.New("invalid FAT32 boot sector")
	}
	dataStart := base + (reserved+fats*fatSectors)*bytesPerSector
	cluster := func(n uint32) ([]byte, error) { return read(dataStart+int64(n-2)*clusterBytes, int(clusterBytes)) }
	next := func(n uint32) (uint32, error) {
		p, err := read(base+reserved*bytesPerSector+int64(n)*4, 4)
		if err != nil {
			return 0, err
		}
		return binary.LittleEndian.Uint32(p) & 0x0FFFFFFF, nil
	}
	var long []uint16
	for n, count := root, 0; n >= 2 && n < 0x0FFFFFF8 && count < 256; count++ {
		entries, err := cluster(n)
		if err != nil {
			return nil, err
		}
		for at := 0; at+32 <= len(entries); at += 32 {
			e := entries[at : at+32]
			switch {
			case e[0] == 0x00:
				return nil, errNotFound
			case e[0] == 0xE5:
				long = nil
				continue
			case e[11] == 0x0F: // a long-name part; the parts come last part first
				if e[0]&0x40 != 0 {
					long = nil
				}
				var part []uint16
				for _, span := range [][2]int{{1, 11}, {14, 26}, {28, 32}} {
					for i := span[0]; i < span[1]; i += 2 {
						part = append(part, binary.LittleEndian.Uint16(e[i:]))
					}
				}
				long = append(part, long...)
				continue
			case e[11]&0x08 != 0: // the volume label
				long = nil
				continue
			}
			name := strings.TrimRight(string(e[0:8]), " ")
			if ext := strings.TrimRight(string(e[8:11]), " "); ext != "" {
				name += "." + ext
			}
			full := lfnText(long)
			long = nil
			if !strings.EqualFold(full, longName) && !strings.EqualFold(name, shortName) {
				continue
			}
			size := int(binary.LittleEndian.Uint32(e[28:]))
			first := uint32(binary.LittleEndian.Uint16(e[20:]))<<16 | uint32(binary.LittleEndian.Uint16(e[26:]))
			if e[11]&0x10 != 0 || size > limit || size > int(clusterBytes) {
				return nil, fmt.Errorf("%s is not a small file", longName)
			}
			if size == 0 {
				return []byte{}, nil
			}
			data, err := cluster(first)
			if err != nil {
				return nil, err
			}
			return data[:size], nil
		}
		if n, err = next(n); err != nil {
			return nil, err
		}
	}
	return nil, errNotFound
}

var (
	errNotFAT32 = errors.New("not a FAT32 volume")
	errNotFound = errors.New("file not found in the root folder")
)

// lfnText decodes a long file name, which ends at a NUL and is padded with 0xFFFF.
func lfnText(units []uint16) string {
	for i, u := range units {
		if u == 0 || u == 0xFFFF {
			units = units[:i]
			break
		}
	}
	return string(utf16.Decode(units))
}

// bootTagShortName is the 8.3 alias Windows gives GeckoFE-BootMedia.id on FAT32.
const bootTagShortName = "CTWINF~1.ID"

var guidText = regexp.MustCompile(`^\{?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}?$`)

// parseBootTag returns the GUID a boot-media tag holds, lower case, or "".
func parseBootTag(p []byte) string {
	text := strings.Trim(string(p), "\uFEFF \r\n\t\x00")
	if !guidText.MatchString(text) {
		return ""
	}
	return strings.ToLower(strings.Trim(text, "{}"))
}
