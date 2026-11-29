package bitlocker

import (
	"bytes"
	"hash/crc32"
	"testing"
)

func TestUsedSpaceOnlyEOWReader(t *testing.T) {
	const (
		partitionSize = 1 << 20
		sectorSize    = 512
		backupOffset  = 0x8000
		backupSize    = 0x1000
		mapOffset     = 0x30000
		clearOffset   = 0x40000
		logOffset     = 0x60000
		logSize       = 3 * 4096
	)
	key := make([]byte, 32)
	for i := range key {
		key[i] = byte(i + 3)
	}
	plain := make([]byte, partitionSize)
	for i := range plain {
		plain[i] = byte(i*29 + i/sectorSize)
	}
	copy(plain[3:11], "-FVE-FS-")
	little.PutUint16(plain[11:], sectorSize)
	usedSpaceOnlyGUID := []byte{0x3b, 0x4d, 0xa8, 0x92, 0x80, 0xdd, 0x0e, 0x4d, 0x9e, 0x4e, 0xb1, 0xe3, 0x28, 0x4e, 0xae, 0xd8}
	copy(plain[160:176], usedSpaceOnlyGUID)
	for i, at := range []int{0x10000, 0x11000, 0x12000} {
		little.PutUint64(plain[176+i*8:], uint64(at))
		writeEOWTestMetadata(plain, at, partitionSize, backupOffset, backupSize)
	}
	little.PutUint64(plain[200:], 0x20000)
	little.PutUint64(plain[208:], 0x21000)
	plain[510], plain[511] = 0x55, 0xaa
	copy(plain[backupOffset+3:backupOffset+11], "NTFS    ")
	plain[backupOffset+510], plain[backupOffset+511] = 0x55, 0xaa

	descriptor := make([]byte, 4096)
	copy(descriptor[:8], "FVE-EOW\x00")
	little.PutUint16(descriptor[8:], 56)
	little.PutUint16(descriptor[10:], 64)
	little.PutUint32(descriptor[12:], sectorSize)
	little.PutUint32(descriptor[16:], 4096)
	little.PutUint32(descriptor[20:], 4096)
	little.PutUint32(descriptor[24:], logSize)
	little.PutUint32(descriptor[28:], 4096)
	little.PutUint64(descriptor[40:], 0x20000)
	little.PutUint64(descriptor[48:], 0x21000)
	little.PutUint32(descriptor[32:], 1)
	little.PutUint64(descriptor[56:], mapOffset)
	copy(plain[0x20000:], descriptor)
	copy(plain[0x21000:], descriptor)
	clear(plain[logOffset : logOffset+logSize])
	logHeader := make([]byte, 50)
	copy(logHeader[:10], "OLRDHEVF2\x00")
	little.PutUint16(logHeader[10:], 1)
	little.PutUint16(logHeader[12:], 2)
	little.PutUint32(logHeader[14:], sectorSize)
	little.PutUint64(logHeader[18:], partitionSize)
	little.PutUint32(logHeader[26:], 4096)
	little.PutUint32(logHeader[30:], 4096)
	little.PutUint32(logHeader[34:], 32)
	little.PutUint32(logHeader[38:], 2)
	copy(plain[logOffset:], logHeader)
	copy(plain[logOffset+logSize-4096:], logHeader)

	recordSize := 36 + partitionSize/4096/8
	mapSize := 4096 + 2*recordSize
	mapData := make([]byte, mapSize)
	copy(mapData[:10], "FVE-EOWBM\x00")
	little.PutUint16(mapData[10:], 60)
	little.PutUint32(mapData[12:], uint32(mapSize))
	little.PutUint64(mapData[28:], partitionSize)
	little.PutUint64(mapData[36:], logOffset)
	little.PutUint32(mapData[44:], 4096)
	little.PutUint32(mapData[48:], uint32(4096+recordSize))
	little.PutUint32(mapData[52:], uint32(recordSize))
	recordCount := uint32(partitionSize / 4096)
	writeEOWTestRecord(mapData[4096:4096+recordSize], 1, recordCount, nil)
	bitmap := bytes.Repeat([]byte{0xff}, int((recordCount+7)/8))
	for _, block := range []int64{
		0,
		0x10000 / 4096, 0x11000 / 4096, 0x12000 / 4096,
		0x20000 / 4096, 0x21000 / 4096,
		mapOffset / 4096, mapOffset/4096 + 1,
		logOffset / 4096, logOffset/4096 + 1, logOffset/4096 + 2,
		clearOffset / 4096,
	} {
		bitmap[block/8] &^= 1 << uint(block%8)
	}
	writeEOWTestRecord(mapData[4096+recordSize:], 2, recordCount, bitmap)
	copy(plain[mapOffset:], mapData)
	original := bytes.Clone(plain)

	for block := 0; block < partitionSize/4096; block++ {
		if bitmap[block/8]&(1<<uint(block%8)) == 0 {
			continue
		}
		for sector := 0; sector < 4096/sectorSize; sector++ {
			at := block*4096 + sector*sectorSize
			encrypted := make([]byte, sectorSize)
			encryptTestSector(encrypted, plain[at:at+sectorSize], int64(at), AESXTS128, key)
			copy(plain[at:at+sectorSize], encrypted)
		}
	}
	encryptedSource := bytes.Clone(plain)
	v, err := Open(bytes.NewReader(encryptedSource), partitionSize)
	if err != nil {
		t.Fatal(err)
	}
	if !v.UsedSpaceOnly {
		t.Fatal("used-space-only layout was not identified")
	}
	ambiguous := bytes.Clone(encryptedSource)
	little.PutUint32(ambiguous[mapOffset+4096+recordSize+20:], 1)
	if _, err := Open(bytes.NewReader(ambiguous), partitionSize); err == nil {
		t.Fatal("ambiguous EOW records were accepted")
	}
	divergent := bytes.Clone(encryptedSource)
	little.PutUint64(divergent[0x21000+56:], 0x31000)
	if _, err := Open(bytes.NewReader(divergent), partitionSize); err == nil {
		t.Fatal("divergent EOW descriptor copies were accepted")
	}
	activeLog := bytes.Clone(encryptedSource)
	activeLog[logOffset+4096] = 1
	if _, err := Open(bytes.NewReader(activeLog), partitionSize); err == nil {
		t.Fatal("active EOW relocation log was accepted")
	}
	reader, err := v.Reader(key)
	if err != nil {
		t.Fatal(err)
	}
	want := bytes.Clone(original)
	copy(want[:backupSize], want[backupOffset:backupOffset+backupSize])
	clear(want[backupOffset : backupOffset+backupSize])
	for _, area := range v.metadata {
		clear(want[area.start : area.start+area.size])
	}
	got := make([]byte, partitionSize)
	if n, err := reader.ReadAt(got, 0); err != nil || n != partitionSize {
		t.Fatalf("read used-space-only volume: %d bytes, %v", n, err)
	}
	if !bytes.Equal(got, want) {
		for i := range got {
			if got[i] != want[i] {
				t.Fatalf("used-space-only stream differs at byte %d: got 0x%02x, want 0x%02x", i, got[i], want[i])
			}
		}
	}
	if !bytes.Equal(got[clearOffset:clearOffset+4096], want[clearOffset:clearOffset+4096]) {
		t.Fatal("unencrypted used-space-only block was not preserved")
	}
	for _, at := range []int{clearOffset + 17, 0x50000 + 19} {
		read := make([]byte, 73)
		n, err := reader.ReadAt(read, int64(at))
		if err != nil || n != len(read) || !bytes.Equal(read, want[at:at+len(read)]) {
			t.Fatalf("unaligned used-space-only read failed at %d: %v", at, err)
		}
	}
}

func writeEOWTestMetadata(volume []byte, at, partitionSize, backupOffset, backupSize int) {
	const (
		blockSize  = 112
		sectorSize = 512
	)
	block := make([]byte, blockSize+8)
	copy(block[:8], "-FVE-FS-")
	little.PutUint16(block[8:], blockSize/16)
	little.PutUint16(block[10:], 2)
	little.PutUint16(block[12:], 4)
	little.PutUint16(block[14:], 4)
	little.PutUint64(block[16:], uint64(partitionSize))
	little.PutUint32(block[28:], uint32(backupSize/sectorSize))
	little.PutUint64(block[56:], uint64(backupOffset))
	little.PutUint32(block[64:], 48)
	little.PutUint32(block[68:], 1)
	little.PutUint32(block[72:], 48)
	little.PutUint32(block[76:], 48)
	little.PutUint16(block[100:], AESXTS128)
	little.PutUint16(block[blockSize:], 400)
	little.PutUint16(block[blockSize+2:], 2)
	little.PutUint32(block[blockSize+4:], crc32.ChecksumIEEE(block[:blockSize]))
	copy(volume[at:], block)
}

func writeEOWTestRecord(record []byte, sequence, count uint32, bitmap []byte) {
	copy(record[:10], "FVE-EOWBR\x00")
	little.PutUint16(record[10:], 36)
	little.PutUint32(record[12:], 4096)
	little.PutUint32(record[16:], count)
	little.PutUint32(record[20:], sequence)
	if bitmap != nil {
		copy(record[36:], bitmap)
	}
}
