package disk

import (
	"bytes"
	"encoding/binary"
	"errors"
	"fmt"
	"math"
	"strings"
)

// BitLocker is the outcome of an encryption scan of one disk (the name is kept for the
// geckodisk protocol: BitLocker was the first and is still the most common case).
type BitLocker struct {
	// Status is "Yes", "No" or "Unknown": whether BitLocker is present.
	Status string
	// Details has one finding per partition, one per line.
	Details string
	// Encryption names every encryption found, such as "BitLocker" or "LUKS; VeraCrypt boot
	// loader", "Possibly encrypted" when only random-looking contents suggest it, "None" or
	// "Unknown".
	Encryption string
}

type volumeKind int

const (
	unrecognised volumeKind = iota
	plain
	bitLocker
	// encrypted is another encryption identified by its signature or partition type.
	encrypted
	// possiblyEncrypted is a container whose encryption cannot be confirmed from its first
	// sector: random-looking contents (VeraCrypt and TrueCrypt have no plain header) or APFS.
	possiblyEncrypted
)

// bitLockerIdentifier is {4967D63B-2E29-4AD8-8399-F6A339E3D001}, present in BitLocker
// (including To Go) boot sectors.
var bitLockerIdentifier = guidBytes(0x4967d63b, 0x2e29, 0x4ad8, [8]byte{0x83, 0x99, 0xf6, 0xa3, 0x39, 0xe3, 0xd0, 0x01})

var microsoftReserved = guidBytes(0xe3c9e316, 0x0b5c, 0x4db8, [8]byte{0x81, 0x7d, 0xf9, 0x2d, 0xf0, 0x02, 0x15, 0xae})

// Apple partition types: Core Storage (the FileVault 2 container on HFS+ Macs) and APFS.
var (
	appleCoreStorage = guidBytes(0x53746f72, 0x6167, 0x11aa, [8]byte{0xaa, 0x11, 0x00, 0x30, 0x65, 0x43, 0xec, 0xac})
	appleAPFS        = guidBytes(0x7c3457ef, 0x0000, 0x11aa, [8]byte{0xaa, 0x11, 0x00, 0x30, 0x65, 0x43, 0xec, 0xac})
)

// classify names the volume whose first sector is given.
func classify(sector []byte) (volumeKind, string) {
	at := func(offset int, text string) bool {
		return offset+len(text) <= len(sector) && string(sector[offset:offset+len(text)]) == text
	}
	switch {
	case len(sector) < 512:
		return unrecognised, "unrecognised"
	case at(3, "-FVE-FS-") || bytes.Contains(sector, bitLockerIdentifier[:]):
		return bitLocker, "BitLocker"
	case at(0, "LUKS\xba\xbe"):
		return encrypted, "LUKS (Linux encryption)"
	case at(32, "NXSB"):
		return possiblyEncrypted, "APFS (FileVault cannot be confirmed without the password)"
	case at(3, "NTFS    "):
		return plain, "NTFS"
	case at(3, "EXFAT   "):
		return plain, "exFAT"
	case at(3, "ReFS\x00\x00\x00\x00"):
		return plain, "ReFS"
	case at(82, "FAT32   "):
		return plain, "FAT32"
	case at(54, "FAT12   ") || at(54, "FAT16   ") || at(54, "FAT     "):
		return plain, "FAT"
	case looksRandom(sector):
		return possiblyEncrypted, "no filesystem; contents look random (possibly VeraCrypt, TrueCrypt or other encryption)"
	default:
		return unrecognised, "unrecognised"
	}
}

// classifyPartition adds what the partition type says to what its first sector shows.
func classifyPartition(p partition, sector []byte) (volumeKind, string) {
	switch p.gptType {
	case appleCoreStorage:
		return encrypted, "Apple Core Storage (FileVault 2 likely)"
	case appleAPFS:
		if kind, name := classify(sector); kind == possiblyEncrypted {
			return kind, name
		}
		return possiblyEncrypted, "APFS (FileVault cannot be confirmed without the password)"
	}
	return classify(sector)
}

// looksRandom reports a sector that looks like encrypted data: byte entropy near the maximum
// and almost no repeated byte pairs. Filesystem headers, text, zeroed and patterned sectors fail
// one test or the other (a repeating 0-255 pattern has full entropy but few distinct pairs).
func looksRandom(sector []byte) bool {
	var counts [256]int
	pairs := map[uint16]bool{}
	for i, b := range sector {
		counts[b]++
		if i > 0 {
			pairs[uint16(sector[i-1])<<8|uint16(b)] = true
		}
	}
	entropy := 0.0
	for _, c := range counts {
		if c > 0 {
			p := float64(c) / float64(len(sector))
			entropy -= p * math.Log2(p)
		}
	}
	// 512 random bytes average about 7.6 bits per byte with ~99% distinct pairs; text and code
	// stay below 6.5 bits per byte.
	return entropy > 7.2 && float64(len(pairs)) > 0.9*float64(len(sector)-1)
}

// bootLoaders are strings found in the boot track (the sectors before the first partition)
// of whole-disk encryption products that replace the Windows boot code.
var bootLoaders = []struct{ marker, name string }{
	{"VeraCrypt", "VeraCrypt boot loader (system encryption)"},
	{"TrueCrypt", "TrueCrypt boot loader (system encryption)"},
	{"PGPGUARD", "Symantec / PGP Whole Disk Encryption boot loader"},
	{"SafeBoot", "McAfee (SafeBoot) Drive Encryption boot loader"},
}

// bootLoaderEncryption names the disk-encryption boot loader in a disk's boot track, or "".
func bootLoaderEncryption(track []byte) string {
	for _, b := range bootLoaders {
		if bytes.Contains(track, []byte(b.marker)) {
			return b.name
		}
	}
	return ""
}

// encryptionSummary names what was found, for the disk list.
func encryptionSummary(found []string, possible, failed bool) string {
	switch {
	case len(found) > 0:
		return strings.Join(found, "; ")
	case possible:
		return "Possibly encrypted"
	case failed:
		return "Unknown"
	default:
		return "None"
	}
}

type partition struct {
	number  int
	offset  int64
	gptType [16]byte
	length  int64
}

const (
	layoutHeaderSize   = 48
	partitionEntrySize = 144
)

// parseLayout lists the partitions in DRIVE_LAYOUT_INFORMATION_EX that can hold a
// filesystem: MBR containers, empty entries and the Microsoft reserved partition are skipped.
// isMBR reports the partition style (the boot track is checked only on MBR disks).
func parseLayout(layout []byte) (partitions []partition, isMBR bool, err error) {
	if len(layout) < layoutHeaderSize {
		return nil, false, errors.New("truncated drive layout")
	}
	style := binary.LittleEndian.Uint32(layout)
	count := int(binary.LittleEndian.Uint32(layout[4:]))
	if count < 0 || len(layout) < layoutHeaderSize+count*partitionEntrySize {
		return nil, false, errors.New("invalid drive layout")
	}
	for i := range count {
		entry := layout[layoutHeaderSize+i*partitionEntrySize:]
		offset := int64(binary.LittleEndian.Uint64(entry[8:]))
		length := int64(binary.LittleEndian.Uint64(entry[16:]))
		if length <= 0 {
			continue
		}
		var gptType [16]byte
		switch style {
		case 0: // MBR
			if t := entry[32]; t == 0x00 || t == 0x05 || t == 0x0F || t == 0x85 {
				continue
			}
		case 1: // GPT
			if gptType = [16]byte(entry[32:48]); gptType == [16]byte{} || gptType == microsoftReserved {
				continue
			}
		default:
			continue
		}
		partitions = append(partitions, partition{int(binary.LittleEndian.Uint32(entry[24:])), offset, gptType, length})
	}
	return partitions, style == 0, nil
}

// describePartitions is one line on the partitions of a disk that gave no volume.
func describePartitions(partitions []partition, isMBR bool, diskSize int64) string {
	if len(partitions) == 0 {
		return "Windows reads no partitions on this disk (no partition table, or one it does not recognise)."
	}
	style := "GPT"
	if isMBR {
		style = "MBR"
	}
	text := fmt.Sprintf("Windows reads %d %s partition(s) on this disk.", len(partitions), style)
	for _, p := range partitions {
		if end := p.offset + p.length; end > diskSize {
			text += fmt.Sprintf(" Partition %d ends %s beyond the end of the disk as the host sees it, as happens when an HPA or DCO is set after partitioning.", p.number, size(end-diskSize))
		}
	}
	return text
}
