package bitlocker

import (
	"bytes"
	"context"
	"encoding/hex"
	"errors"
	"fmt"
	"strings"
)

type Credential struct {
	Type string `json:"type"` // password, recovery, vmk, fvek, bek, clear
	Text string `json:"text,omitempty"`
	BEK  []byte `json:"bek,omitempty"`
}

// Keys must never be written to routine acquisition reports or logs.
type Keys struct {
	VMK      []byte
	FVEK     []byte
	Recovery []string
}

func (k *Keys) Clear() {
	clear(k.VMK)
	clear(k.FVEK)
	for i := range k.Recovery {
		k.Recovery[i] = ""
	}
	k.VMK, k.FVEK, k.Recovery = nil, nil, nil
}

func wrapped(body, key []byte) ([]byte, error) {
	if len(body) < 40 {
		return nil, errors.New("truncated authenticated key value")
	}
	plain, err := OpenKey(key, body[:12], body[28:], body[12:28])
	if err != nil {
		return nil, err
	}
	defer clear(plain)
	if len(plain) < 12 || int(little.Uint32(plain)) != len(plain) || little.Uint16(plain[4:]) != 1 {
		return nil, errors.New("authenticated key has an unsupported structure")
	}
	return append([]byte(nil), plain[12:]...), nil
}

func hexKey(text string, length int) ([]byte, error) {
	p, err := hex.DecodeString(text)
	if err != nil || len(p) != length {
		clear(p)
		return nil, errors.New("hexadecimal key has an invalid length or encoding")
	}
	return p, nil
}

// Unlock authenticates the supplied credential against this volume's metadata,
// then checks that its sector key decrypts a structurally valid NTFS boot record.
// FVEK-only access has no CCM authentication and cannot recover a VMK.
func (v *Volume) Unlock(ctx context.Context, credential Credential) (*Keys, error) {
	k := &Keys{}
	ok := false
	defer func() {
		if !ok {
			k.Clear()
		}
	}()
	switch credential.Type {
	case "fvek":
		key, err := hex.DecodeString(credential.Text)
		if err != nil {
			clear(key)
			return nil, errors.New("invalid FVEK hexadecimal encoding")
		}
		k.FVEK = key
	case "vmk":
		key, err := hexKey(credential.Text, 32)
		if err != nil {
			return nil, err
		}
		k.VMK = key
	case "password", "recovery", "bek", "clear":
		for _, e := range v.items {
			if err := ctx.Err(); err != nil {
				return nil, err
			}
			if e.value != 8 {
				continue
			}
			key, err := unlockProtector(ctx, e, credential)
			if err != nil {
				return nil, err
			}
			if key != nil {
				k.VMK = key
				break
			}
		}
		if k.VMK == nil {
			return nil, errors.New("credential did not authenticate any matching protector; check the credential and volume")
		}
	default:
		return nil, errors.New("unsupported credential type")
	}
	if k.FVEK == nil {
		for _, e := range v.items {
			if e.kind == 3 && e.value == 5 {
				key, err := wrapped(e.body, k.VMK)
				if err != nil {
					return nil, errors.New("VMK did not authenticate the volume encryption key")
				}
				k.FVEK = key
				break
			}
		}
		if k.FVEK == nil {
			return nil, errors.New("volume has no supported encrypted FVEK")
		}
	}
	reader, err := v.Reader(k.FVEK)
	if err != nil {
		return nil, err
	}
	boot := make([]byte, v.SectorSize)
	defer clear(boot)
	if _, err := reader.ReadAt(boot, 0); err != nil {
		return nil, err
	}
	if string(boot[3:11]) != "NTFS    " || int(little.Uint16(boot[11:])) != v.SectorSize ||
		boot[510] != 0x55 || boot[511] != 0xaa {
		return nil, errors.New("sector key did not yield a supported NTFS boot record; no decrypted stream is approved")
	}
	ntfsSectors := little.Uint64(boot[40:])
	if ntfsSectors == 0 || ntfsSectors > uint64(v.Size/int64(v.SectorSize)) ||
		uint64(v.Size/int64(v.SectorSize))-ntfsSectors > 1 {
		return nil, errors.New("decrypted NTFS geometry does not match the selected partition")
	}
	if len(k.VMK) > 0 {
		k.Recovery, err = v.recoveryPasswords(k.VMK)
		if err != nil {
			return nil, err
		}
	}
	ok = true
	return k, nil
}

func unlockProtector(ctx context.Context, e entry, c Credential) ([]byte, error) {
	if len(e.body) < 28 {
		return nil, errors.New("truncated VMK protector")
	}
	protection := little.Uint16(e.body[26:])
	types := map[string]uint16{"clear": 0, "bek": 0x200, "recovery": 0x800, "password": 0x2000}
	if protection != types[c.Type] {
		return nil, nil
	}
	properties, err := entries(e.body[28:])
	if err != nil {
		return nil, err
	}
	var key []byte
	defer func() { clear(key) }()
	switch c.Type {
	case "password", "recovery":
		for _, p := range properties {
			if p.value != 3 {
				continue
			}
			if len(p.body) < 20 {
				return nil, errors.New("truncated stretch-key property")
			}
			salt := [16]byte(p.body[4:20])
			var derived [32]byte
			if c.Type == "password" {
				derived, err = StretchPassword(ctx, c.Text, salt)
			} else {
				derived, err = StretchRecovery(ctx, c.Text, salt)
			}
			if err != nil {
				return nil, err
			}
			key = append([]byte(nil), derived[:]...)
			clear(derived[:])
			break
		}
	case "clear":
		for _, p := range properties {
			if p.value == 1 && len(p.body) == 36 {
				key = append([]byte(nil), p.body[4:]...)
				break
			}
		}
	case "bek":
		key, err = bekKey(c.BEK, e.body[:16])
		if err != nil {
			return nil, err
		}
	}
	if len(key) != 32 {
		return nil, nil
	}
	for _, p := range properties {
		if p.value == 5 {
			vmk, authErr := wrapped(p.body, key)
			if authErr != nil {
				continue // A nonmatching credential may match another protector.
			}
			if len(vmk) != 32 {
				clear(vmk)
				return nil, errors.New("authenticated VMK has an invalid length")
			}
			return vmk, nil
		}
	}
	return nil, nil
}

func bekKey(p, id []byte) ([]byte, error) {
	if len(p) < 48 || len(p) > 1<<20 || int(little.Uint32(p)) != len(p) ||
		little.Uint32(p[4:]) != 1 || little.Uint32(p[8:]) != 48 {
		return nil, errors.New("invalid external-key file header")
	}
	items, err := entries(p[48:])
	if err != nil {
		return nil, err
	}
	for _, e := range items {
		if e.value != 9 || len(e.body) < 24 || !bytes.Equal(e.body[:16], id) {
			continue
		}
		properties, err := entries(e.body[24:])
		if err != nil {
			return nil, err
		}
		for _, p := range properties {
			if p.value == 1 && len(p.body) == 36 {
				return append([]byte(nil), p.body[4:]...), nil
			}
		}
	}
	return nil, nil
}

func (v *Volume) recoveryPasswords(vmk []byte) ([]string, error) {
	var passwords []string
	for _, e := range v.items {
		if e.value != 8 || len(e.body) < 28 || little.Uint16(e.body[26:]) != 0x800 {
			continue
		}
		properties, err := entries(e.body[28:])
		if err != nil {
			return nil, errors.New("malformed cached recovery protector properties")
		}
		for _, p := range properties {
			if p.value != 3 || len(p.body) < 20 {
				continue
			}
			nested, err := entries(p.body[20:])
			if err != nil {
				return nil, errors.New("malformed cached recovery stretch-key properties")
			}
			for _, candidate := range nested {
				if candidate.value != 5 {
					continue
				}
				recovery, err := wrapped(candidate.body, vmk)
				if err != nil {
					continue // Optional cached material may not be present or decryptable.
				}
				if len(recovery) == 16 {
					groups := make([]string, 8)
					for i := range groups {
						groups[i] = fmt.Sprintf("%06d", uint32(little.Uint16(recovery[i*2:]))*11)
					}
					passwords = append(passwords, strings.Join(groups, "-"))
				}
				clear(recovery)
			}
		}
	}
	return passwords, nil
}
