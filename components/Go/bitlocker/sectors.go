package bitlocker

import (
	"crypto/aes"
	"crypto/cipher"
	"encoding/binary"
	"errors"
	"fmt"
)

const (
	AESCBC128 uint16 = 0x8002
	AESCBC256 uint16 = 0x8003
	AESXTS128 uint16 = 0x8004
	AESXTS256 uint16 = 0x8005
)

// SectorCipher decrypts sector data only. It does not implement volume
// reconstruction, relocation, conversion-state handling, or metadata parsing.
type SectorCipher struct {
	method uint16
	data   cipher.Block
	tweak  cipher.Block
}

func NewSectorCipher(method uint16, fvek []byte) (*SectorCipher, error) {
	length := 0
	switch method {
	case AESCBC128:
		length = 16
	case AESCBC256, AESXTS128:
		length = 32
	case AESXTS256:
		length = 64
	default:
		return nil, fmt.Errorf("unsupported BitLocker sector cipher: 0x%04x", method)
	}
	if len(fvek) != length {
		return nil, errors.New("FVEK length does not match the volume's encryption method")
	}
	c := &SectorCipher{method: method}
	var err error
	if method == AESXTS128 || method == AESXTS256 {
		if equalKeys(fvek[:length/2], fvek[length/2:]) {
			return nil, errors.New("XTS data and tweak keys must differ")
		}
		c.data, err = aes.NewCipher(fvek[:length/2])
		if err == nil {
			c.tweak, err = aes.NewCipher(fvek[length/2:])
		}
	} else {
		c.data, err = aes.NewCipher(fvek)
	}
	return c, err
}

func equalKeys(a, b []byte) bool {
	var diff byte
	for i := range a {
		diff |= a[i] ^ b[i]
	}
	return diff == 0
}

// Decrypt takes the sector's actual byte offset relative to the BitLocker
// volume, not the whole physical disk or its reconstructed logical location.
func (c *SectorCipher) Decrypt(sector []byte, volumeOffset int64) ([]byte, error) {
	if (len(sector) != 512 && len(sector) != 4096) || volumeOffset < 0 || volumeOffset%int64(len(sector)) != 0 {
		return nil, errors.New("sector size must be 512 or 4096 bytes with a nonnegative aligned volume offset")
	}
	out := make([]byte, len(sector))
	c.decryptInto(out, sector, volumeOffset)
	return out, nil
}

func (c *SectorCipher) decryptInto(out, sector []byte, volumeOffset int64) {
	var iv [16]byte
	defer clear(iv[:])
	if c.method == AESCBC128 || c.method == AESCBC256 {
		binary.LittleEndian.PutUint64(iv[:], uint64(volumeOffset))
		c.data.Encrypt(iv[:], iv[:])
		cipher.NewCBCDecrypter(c.data, iv[:]).CryptBlocks(out, sector)
		return
	}
	binary.LittleEndian.PutUint64(iv[:], uint64(volumeOffset/int64(len(sector))))
	c.tweak.Encrypt(iv[:], iv[:])
	var temp [16]byte
	defer clear(temp[:])
	for offset := 0; offset < len(sector); offset += 16 {
		for i := range temp {
			temp[i] = sector[offset+i] ^ iv[i]
		}
		c.data.Decrypt(temp[:], temp[:])
		for i := range temp {
			out[offset+i] = temp[i] ^ iv[i]
		}
		multiplyX(&iv)
	}
}

func multiplyX(tweak *[16]byte) {
	var carry byte
	for i := range tweak {
		next := tweak[i] >> 7
		tweak[i] = tweak[i]<<1 | carry
		carry = next
	}
	tweak[0] ^= 0x87 & (0 - carry)
}
