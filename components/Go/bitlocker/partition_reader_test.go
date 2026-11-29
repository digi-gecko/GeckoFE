package bitlocker

import (
	"bytes"
	"errors"
	"hash/crc32"
	"io"
	"testing"
)

type sectorOnlyReader struct {
	source io.ReaderAt
	sector int64
	calls  int
}

func (r *sectorOnlyReader) ReadAt(p []byte, at int64) (int, error) {
	r.calls++
	if at%r.sector != 0 || int64(len(p))%r.sector != 0 {
		return 0, errors.New("raw device rejected a non-sector-aligned read")
	}
	return r.source.ReadAt(p, at)
}

func TestPartitionReaderRawDeviceAlignment(t *testing.T) {
	for _, sector := range []int{512, 4096} {
		data := make([]byte, sector*8)
		for i := range data {
			data[i] = byte(i*31 + i/sector)
		}
		original := bytes.Clone(data)
		raw := &sectorOnlyReader{source: bytes.NewReader(data), sector: int64(sector)}
		r, err := PartitionReader(raw, int64(sector*2), int64(sector*4), sector)
		if err != nil {
			t.Fatal(err)
		}
		for _, span := range []struct{ at, n int }{{0, 64}, {0, 936}, {17, 1024}, {sector, sector * 2}, {sector*4 - 7, 20}} {
			got := make([]byte, span.n)
			n, err := r.ReadAt(got, int64(span.at))
			wantCount := min(span.n, sector*4-span.at)
			if n != wantCount || !bytes.Equal(got[:n], data[sector*2+span.at:sector*2+span.at+n]) {
				t.Fatal("partition bytes differ")
			}
			if wantCount < span.n && !errors.Is(err, io.EOF) {
				t.Fatal("missing boundary EOF")
			}
			if wantCount == span.n && err != nil {
				t.Fatal(err)
			}
		}
		calls := raw.calls
		if _, err := r.ReadAt(make([]byte, 1), -1); err == nil {
			t.Fatal("negative offset accepted")
		}
		if n, err := r.ReadAt(make([]byte, 1), int64(sector*4)); n != 0 || !errors.Is(err, io.EOF) {
			t.Fatal("partition end not enforced")
		}
		if calls != raw.calls {
			t.Fatal("out-of-partition request touched source")
		}
		if !bytes.Equal(data, original) {
			t.Fatal("source mutated")
		}
	}
}

func TestOpenMetadataOnSectorOnlyDevice(t *testing.T) {
	for _, sector := range []int{512, 4096} {
		p := make([]byte, sector*128)
		copy(p[3:], "-FVE-FS-")
		p[510], p[511] = 0x55, 0xaa
		little.PutUint16(p[11:], uint16(sector))
		copy(p[160:], []byte{0x3b, 0xd6, 0x67, 0x49, 0x29, 0x2e, 0xd8, 0x4a, 0x83, 0x99, 0xf6, 0xa3, 0x39, 0xe3, 0xd0, 0x01})
		for i := 0; i < 3; i++ {
			at := sector * (16 + i*16)
			little.PutUint64(p[176+i*8:], uint64(at))
			b := p[at : at+sector]
			copy(b, "-FVE-FS-")
			little.PutUint16(b[8:], 7) // 112-byte block plus validation footer.
			little.PutUint16(b[10:], 2)
			little.PutUint16(b[12:], 4)
			little.PutUint16(b[14:], 4)
			little.PutUint64(b[16:], uint64(len(p)))
			little.PutUint32(b[28:], 1)
			little.PutUint64(b[56:], uint64(sector*64))
			little.PutUint32(b[64:], 48)
			little.PutUint32(b[68:], 1)
			little.PutUint32(b[72:], 48)
			little.PutUint32(b[76:], 48)
			little.PutUint16(b[100:], AESCBC128)
			little.PutUint16(b[112:], uint16(sector-112))
			little.PutUint16(b[114:], 2)
			little.PutUint32(b[116:], crc32.ChecksumIEEE(b[:112]))
		}
		want, err := Open(bytes.NewReader(p), int64(len(p)))
		if err != nil {
			t.Fatal(err)
		}
		disk := append(make([]byte, sector*2), p...)
		raw := &sectorOnlyReader{source: bytes.NewReader(disk), sector: int64(sector)}
		// Confirm that the old direct metadata reader reproduces the device failure.
		if _, err := Open(io.NewSectionReader(raw, int64(sector*2), int64(len(p))), int64(len(p))); err == nil {
			t.Fatal("sector-only device did not reproduce unaligned metadata failure")
		}
		partition, err := PartitionReader(raw, int64(sector*2), int64(len(p)), sector)
		if err != nil {
			t.Fatal(err)
		}
		got, err := Open(partition, int64(len(p)))
		if err != nil {
			t.Fatal(err)
		}
		if got.Fingerprint != want.Fingerprint {
			t.Fatal("aligned reads changed metadata fingerprint")
		}
	}
}

func TestPartitionReaderRejectsInvalidGeometryAndShortReads(t *testing.T) {
	for _, v := range []struct {
		offset, size int64
		sector       int
	}{
		{-512, 512, 512}, {1, 512, 512}, {0, 513, 512}, {0, 0, 512}, {0, 512, 1024}, {1<<63 - 512, 1024, 512},
	} {
		if _, err := PartitionReader(bytes.NewReader(nil), v.offset, v.size, v.sector); err == nil {
			t.Fatal("invalid geometry accepted")
		}
	}
	r, err := PartitionReader(bytes.NewReader(make([]byte, 16)), 0, 512, 512)
	if err != nil {
		t.Fatal(err)
	}
	p := bytes.Repeat([]byte{0xab}, 64)
	if n, err := r.ReadAt(p, 0); n != 0 || err == nil || !bytes.Equal(p, bytes.Repeat([]byte{0xab}, 64)) {
		t.Fatal("failed physical read exposed partial metadata")
	}
}
