package disk

import (
	"encoding/binary"
	"errors"
	"strings"
	"testing"
	"unicode/utf16"
)

// fatVolume builds a small FAT32 volume: 512-byte sectors, one sector per cluster, the root
// folder in cluster 2 and each file's data in the clusters after it.
func fatVolume(t *testing.T, files map[string]string, deleted bool) []byte {
	t.Helper()
	const reserved, fats, fatSectors = 32, 2, 8
	p := make([]byte, (reserved+fats*fatSectors+64)*512)
	b := p[:512]
	binary.LittleEndian.PutUint16(b[11:], 512)
	b[13] = 1
	binary.LittleEndian.PutUint16(b[14:], reserved)
	b[16] = fats
	binary.LittleEndian.PutUint32(b[36:], fatSectors)
	binary.LittleEndian.PutUint32(b[44:], 2)
	copy(b[82:], "FAT32   ")
	b[510], b[511] = 0x55, 0xAA
	fat := p[reserved*512:]
	end := func(n uint32) { binary.LittleEndian.PutUint32(fat[n*4:], 0x0FFFFFFF) }
	end(2)
	data := func(n uint32) []byte { return p[(reserved+fats*fatSectors+int(n)-2)*512:][:512] }
	root := data(2)
	at := 0
	put := func(e []byte) { copy(root[at:], e); at += 32 }
	if deleted {
		e := make([]byte, 32)
		copy(e, "\xE5TWINF~1ID ")
		put(e)
	}
	next := uint32(3)
	for name, content := range files {
		short := shortAlias(name)
		units := append(utf16.Encode([]rune(name)), 0)
		parts := (len(units) + 12) / 13
		for part := parts; part >= 1; part-- {
			e := make([]byte, 32)
			e[0] = byte(part)
			if part == parts {
				e[0] |= 0x40
			}
			e[11] = 0x0F
			chunk := make([]uint16, 13)
			for i := range chunk {
				chunk[i] = 0xFFFF
				if k := (part-1)*13 + i; k < len(units) {
					chunk[i] = units[k]
				}
			}
			for i, offset := range []int{1, 3, 5, 7, 9, 14, 16, 18, 20, 22, 24, 28, 30} {
				binary.LittleEndian.PutUint16(e[offset:], chunk[i])
			}
			put(e)
		}
		e := make([]byte, 32)
		copy(e, short)
		e[11] = 0x20
		binary.LittleEndian.PutUint16(e[26:], uint16(next))
		binary.LittleEndian.PutUint32(e[28:], uint32(len(content)))
		put(e)
		copy(data(next), content)
		end(next)
		next++
	}
	return p
}

// shortAlias is a fixed 11-byte 8.3 name for the test files.
func shortAlias(name string) string {
	if name == "GeckoFE-BootMedia.id" {
		return "CTWINF~1ID "
	}
	base := strings.ToUpper(strings.SplitN(name, ".", 2)[0])
	return (base + "        ")[:8] + "TXT"
}

func memory(p []byte) readAt {
	return func(offset int64, length int) ([]byte, error) {
		if offset < 0 || offset+int64(length) > int64(len(p)) {
			return nil, errors.New("read past the end")
		}
		return p[offset : offset+int64(length)], nil
	}
}

func TestReadFATFile(t *testing.T) {
	tag := "56eef43e-3168-49d9-84e7-23b976f7d966"
	volume := fatVolume(t, map[string]string{"README.txt": "hello", "GeckoFE-BootMedia.id": "\xef\xbb\xbf" + strings.ToUpper(tag) + "\r\n"}, true)
	// The volume starts 1 MiB into the disk, as a partition does.
	disk := append(make([]byte, 1<<20), volume...)
	data, err := readFATFile(memory(disk), 1<<20, "GeckoFE-BootMedia.id", bootTagShortName, 128)
	if err != nil || parseBootTag(data) != tag {
		t.Fatalf("tag not read: %q %v", data, err)
	}
	if data, err := readFATFile(memory(disk), 1<<20, "geckofe-bootmedia.ID", "X", 128); err != nil || parseBootTag(data) != tag {
		t.Fatal("the long name was not matched case-insensitively:", err)
	}
	if _, err := readFATFile(memory(disk), 1<<20, "missing.id", "MISSING.ID", 128); !errors.Is(err, errNotFound) {
		t.Fatal("a missing file was found:", err)
	}
	if _, err := readFATFile(memory(disk), 0, "GeckoFE-BootMedia.id", bootTagShortName, 128); !errors.Is(err, errNotFAT32) {
		t.Fatal("zeros were taken for FAT32:", err)
	}
	ntfs := make([]byte, 4096)
	copy(ntfs[3:], "NTFS    ")
	if _, err := readFATFile(memory(ntfs), 0, "GeckoFE-BootMedia.id", bootTagShortName, 128); !errors.Is(err, errNotFAT32) {
		t.Fatal("NTFS was taken for FAT32:", err)
	}
	if _, err := readFATFile(memory(disk), 1<<20, "README.txt", "README.TXT", 2); err == nil {
		t.Fatal("a file larger than the limit was returned")
	}
	if parseBootTag([]byte("not a guid")) != "" {
		t.Fatal("an invalid tag was accepted")
	}
}
