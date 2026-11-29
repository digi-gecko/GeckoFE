// Package bitlocker implements GeckoFE's independently written BitLocker primitives.
// It does not mount, unlock, or modify Windows volumes.
package bitlocker

import (
	"context"
	"crypto/sha256"
	"encoding/binary"
	"errors"
	"strings"
	"unicode/utf16"
	"unicode/utf8"
)

// RecoveryPassword decodes a BitLocker numerical password into its 128-bit material.
// Each of the eight six-digit groups encodes a little-endian uint16 multiplied by 11.
func RecoveryPassword(text string) ([16]byte, error) {
	var material [16]byte
	groups := strings.Split(text, "-")
	if len(groups) != 8 {
		return material, errors.New("recovery password must contain eight six-digit groups separated by hyphens")
	}
	for i, group := range groups {
		if len(group) != 6 {
			clear(material[:])
			return material, errors.New("each recovery-password group must contain exactly six ASCII digits")
		}
		n := uint32(0)
		for _, c := range []byte(group) {
			if c < '0' || c > '9' {
				clear(material[:])
				return material, errors.New("recovery password contains a non-digit")
			}
			n = n*10 + uint32(c-'0')
		}
		if n%11 != 0 || n/11 > 65535 {
			clear(material[:])
			return material, errors.New("invalid recovery-password group checksum or range")
		}
		binary.LittleEndian.PutUint16(material[i*2:], uint16(n/11))
	}
	return material, nil
}

// StretchRecovery derives the key-encryption key, not the VMK. Authenticating and
// decrypting the matching metadata's CCM value is required before accepting a credential.
func StretchRecovery(ctx context.Context, password string, salt [16]byte) ([32]byte, error) {
	material, err := RecoveryPassword(password)
	if err != nil {
		return [32]byte{}, err
	}
	defer clear(material[:])
	initial := sha256.Sum256(material[:])
	defer clear(initial[:])
	return stretch(ctx, initial, salt)
}

// StretchPassword hashes the UTF-16LE password twice before BitLocker's stretching.
// Passwords are not trimmed, normalised, case-folded or terminated with a zero code unit.
func StretchPassword(ctx context.Context, password string, salt [16]byte) ([32]byte, error) {
	if !utf8.ValidString(password) || strings.ContainsRune(password, '\x00') {
		return [32]byte{}, errors.New("password must be valid Unicode without NUL characters")
	}
	units := utf16.Encode([]rune(password))
	defer clear(units)
	encoded := make([]byte, len(units)*2)
	defer clear(encoded)
	for i, unit := range units {
		binary.LittleEndian.PutUint16(encoded[i*2:], unit)
	}
	first := sha256.Sum256(encoded)
	defer clear(first[:])
	initial := sha256.Sum256(first[:])
	defer clear(initial[:])
	return stretch(ctx, initial, salt)
}

func stretch(ctx context.Context, initial [32]byte, salt [16]byte) ([32]byte, error) {
	var state [88]byte
	defer clear(state[:])
	copy(state[32:64], initial[:])
	copy(state[64:80], salt[:])
	var digest [32]byte
	defer clear(digest[:])
	for i := uint64(0); i < 1<<20; i++ {
		if i%4096 == 0 {
			if err := ctx.Err(); err != nil {
				return [32]byte{}, err
			}
		}
		binary.LittleEndian.PutUint64(state[80:], i)
		digest = sha256.Sum256(state[:])
		copy(state[:32], digest[:])
	}
	if err := ctx.Err(); err != nil {
		return [32]byte{}, err
	}
	return digest, nil
}
