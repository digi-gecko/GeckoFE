package bitlocker

import (
	"crypto/aes"
	"crypto/cipher"
	"crypto/subtle"
	"errors"
)

// OpenKey authenticates a BitLocker AES-CCM key value. The tag is supplied
// separately, as it precedes the ciphertext in BitLocker metadata.
// No plaintext is returned on authentication failure.
func OpenKey(key, nonce, ciphertext, tag []byte) ([]byte, error) {
	if len(key) != 32 || len(nonce) != 12 || len(tag) != 16 {
		return nil, errors.New("BitLocker key wrapping requires a 256-bit key, 12-byte nonce and 16-byte tag")
	}
	if len(ciphertext) < 12 || len(ciphertext) > 65535 {
		return nil, errors.New("invalid wrapped-key length")
	}
	block, err := aes.NewCipher(key)
	if err != nil {
		return nil, err
	}
	return openCCM(block, nonce, ciphertext, tag, nil)
}

// openCCM also accepts associated data for independent RFC 3610 test vectors.
// BitLocker key values have none.
func openCCM(block cipher.Block, nonce, ciphertext, tag, associated []byte) ([]byte, error) {
	lengthBytes := 15 - len(nonce)
	if block.BlockSize() != 16 || lengthBytes < 2 || lengthBytes > 8 ||
		len(tag) < 4 || len(tag) > 16 || len(tag)%2 != 0 || len(associated) >= 0xff00 {
		return nil, errors.New("invalid CCM parameters")
	}
	if lengthBytes < 8 && uint64(len(ciphertext)) >= uint64(1)<<(8*lengthBytes) {
		return nil, errors.New("CCM plaintext exceeds length encoding")
	}
	var counter, mask [16]byte
	defer clear(counter[:])
	defer clear(mask[:])
	counter[0] = byte(lengthBytes - 1)
	copy(counter[1:], nonce)
	block.Encrypt(mask[:], counter[:])
	var expected [16]byte
	defer clear(expected[:])
	for i := range tag {
		expected[i] = tag[i] ^ mask[i]
	}
	plain := make([]byte, len(ciphertext))
	for offset, n := 0, uint64(1); offset < len(ciphertext); offset, n = offset+16, n+1 {
		putBigLength(counter[16-lengthBytes:], n)
		block.Encrypt(mask[:], counter[:])
		for j := 0; j < min(16, len(ciphertext)-offset); j++ {
			plain[offset+j] = ciphertext[offset+j] ^ mask[j]
		}
	}

	var mac, input [16]byte
	defer clear(mac[:])
	defer clear(input[:])
	input[0] = byte(((len(tag)-2)/2)<<3 | (lengthBytes - 1))
	if len(associated) > 0 {
		input[0] |= 0x40
	}
	copy(input[1:], nonce)
	putBigLength(input[16-lengthBytes:], uint64(len(plain)))
	block.Encrypt(mac[:], input[:])
	absorb := func(data []byte) {
		for len(data) > 0 {
			clear(input[:])
			n := min(len(data), 16)
			copy(input[:], data[:n])
			for i := range mac {
				input[i] ^= mac[i]
			}
			block.Encrypt(mac[:], input[:])
			data = data[n:]
		}
	}
	if len(associated) > 0 {
		aad := make([]byte, 2+len(associated))
		aad[0], aad[1] = byte(len(associated)>>8), byte(len(associated))
		copy(aad[2:], associated)
		absorb(aad)
		clear(aad)
	}
	absorb(plain)
	if subtle.ConstantTimeCompare(mac[:len(tag)], expected[:len(tag)]) != 1 {
		clear(plain)
		return nil, errors.New("key authentication failed: credential does not match or metadata is damaged")
	}
	return plain, nil
}

func putBigLength(dst []byte, n uint64) {
	for i := len(dst) - 1; i >= 0; i-- {
		dst[i] = byte(n)
		n >>= 8
	}
}
