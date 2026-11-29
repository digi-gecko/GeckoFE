package bitlocker

import (
	"bytes"
	"crypto/aes"
	"crypto/cipher"
	"encoding/binary"
	"errors"
	"io"
	"testing"
)

func TestReaderRemappingZeroingAndUnalignedReads(t *testing.T) {
	for _, method := range []uint16{AESCBC128, AESCBC256, AESXTS128, AESXTS256} {
		for _, size := range []int{512, 4096} {
			keySize := map[uint16]int{AESCBC128: 16, AESCBC256: 32, AESXTS128: 32, AESXTS256: 64}[method]
			key := make([]byte, keySize)
			for i := range key {
				key[i] = byte(i + 1)
			}
			total := size * 128
			plain := make([]byte, total)
			for i := range plain {
				plain[i] = byte(i*37 + i/size)
			}
			encrypted := make([]byte, total)
			for at := 0; at < total; at += size {
				encryptTestSector(encrypted[at:at+size], plain[at:at+size], int64(at), method, key)
			}
			originalCiphertext := bytes.Clone(encrypted)
			v := &Volume{Size: int64(total), SectorSize: size, Method: method, backup: region{int64(size * 40), int64(size * 2)},
				metadata: []region{{int64(size * 16), int64(size * 4)}, {int64(size * 64), int64(size * 4)}, {int64(size * 100), int64(size * 4)}}, source: bytes.NewReader(encrypted)}
			want := append([]byte(nil), plain...)
			copy(want[:size*2], plain[size*40:size*42])
			for _, r := range append([]region{v.backup}, v.metadata...) {
				clear(want[r.start : r.start+r.size])
			}
			reader, err := v.Reader(key)
			if err != nil {
				t.Fatal(err)
			}
			got := make([]byte, total)
			if n, err := reader.ReadAt(got, 0); err != nil || n != total || !bytes.Equal(got, want) {
				t.Fatalf("aligned reconstruction differs: cipher %x sector %d: %v", method, size, err)
			}
			for _, span := range []struct{ at, n int }{{1, size * 4}, {size*15 + 7, size * 6}, {size*39 + 19, size * 4}, {total - 19, 32}} {
				dst := make([]byte, span.n)
				n, err := reader.ReadAt(dst, int64(span.at))
				count := min(span.n, total-span.at)
				if n != count || !bytes.Equal(dst[:n], want[span.at:span.at+n]) {
					t.Fatal("unaligned reconstruction differs")
				}
				if count < span.n && !errors.Is(err, io.EOF) {
					t.Fatal("missing EOF at end of partition")
				}
				if count == span.n && err != nil {
					t.Fatal(err)
				}
			}
			if n, err := reader.ReadAt(make([]byte, 512), int64(total)); n != 0 || !errors.Is(err, io.EOF) {
				t.Fatal("past-end read accepted")
			}
			if _, err := reader.ReadAt(make([]byte, 1), -1); err == nil {
				t.Fatal("negative offset accepted")
			}
			if !bytes.Equal(originalCiphertext, readAllTest(t, v.source, total)) {
				t.Fatal("encrypted source changed")
			}
		}
	}
}

func readAllTest(t *testing.T, r io.ReaderAt, n int) []byte {
	t.Helper()
	p := make([]byte, n)
	if _, err := r.ReadAt(p, 0); err != nil {
		t.Fatal(err)
	}
	return p
}

func encryptTestSector(dst, src []byte, at int64, method uint16, key []byte) {
	var iv [16]byte
	if method == AESCBC128 || method == AESCBC256 {
		b, _ := aes.NewCipher(key)
		binary.LittleEndian.PutUint64(iv[:], uint64(at))
		b.Encrypt(iv[:], iv[:])
		cipher.NewCBCEncrypter(b, iv[:]).CryptBlocks(dst, src)
		return
	}
	a, _ := aes.NewCipher(key[:len(key)/2])
	b, _ := aes.NewCipher(key[len(key)/2:])
	binary.LittleEndian.PutUint64(iv[:], uint64(at/int64(len(src))))
	b.Encrypt(iv[:], iv[:])
	var block [16]byte
	for at := 0; at < len(src); at += 16 {
		for i := range block {
			block[i] = src[at+i] ^ iv[i]
		}
		a.Encrypt(block[:], block[:])
		for i := range block {
			dst[at+i] = block[i] ^ iv[i]
		}
		// Polynomial multiplication deliberately expressed differently from the reader.
		high := iv[15]&0x80 != 0
		for i := 15; i > 0; i-- {
			iv[i] = iv[i]<<1 | iv[i-1]>>7
		}
		iv[0] <<= 1
		if high {
			iv[0] ^= 0x87
		}
	}
}

func TestBEKStructureAndGUIDBinding(t *testing.T) {
	id := bytes.Repeat([]byte{0x42}, 16)
	key := bytes.Repeat([]byte{0x77}, 32)
	// Header + external-key entry + GUID/timestamp + key property.
	p := make([]byte, 48+8+24+8+4+32)
	little.PutUint32(p, uint32(len(p)))
	little.PutUint32(p[4:], 1)
	little.PutUint32(p[8:], 48)
	little.PutUint16(p[48:], uint16(len(p)-48))
	little.PutUint16(p[50:], 6)
	little.PutUint16(p[52:], 9)
	little.PutUint16(p[54:], 1)
	copy(p[56:], id)
	little.PutUint16(p[80:], 44)
	little.PutUint16(p[84:], 1)
	little.PutUint16(p[86:], 1)
	copy(p[92:], key)
	got, err := bekKey(p, id)
	if err != nil || !bytes.Equal(got, key) {
		t.Fatal("valid synthetic BEK structure rejected", err)
	}
	got, err = bekKey(p, make([]byte, 16))
	if err != nil || got != nil {
		t.Fatal("BEK GUID mismatch was accepted")
	}
	p[0] ^= 1
	if _, err := bekKey(p, id); err == nil {
		t.Fatal("invalid BEK size accepted")
	}
}
