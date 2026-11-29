package bitlocker

import (
	"errors"
	"io"
)

type Reader struct {
	volume *Volume
	cipher *SectorCipher
}

// Reader constructs a partition-sized, read-only decrypted view. It preserves
// the encrypted source, remaps the original boot sectors, and hides metadata
// reservations and the relocated boot-sector storage with zeroes.
func (v *Volume) Reader(fvek []byte) (*Reader, error) {
	c, err := NewSectorCipher(v.Method, fvek)
	if err != nil {
		return nil, err
	}
	return &Reader{v, c}, nil
}

func (r *Reader) ReadAt(p []byte, at int64) (int, error) {
	if at < 0 {
		return 0, errors.New("negative decrypted-stream offset")
	}
	if len(p) == 0 {
		return 0, nil
	}
	v := r.volume
	if at >= v.Size {
		return 0, io.EOF
	}
	if at%int64(v.SectorSize) == 0 && len(p)%v.SectorSize == 0 {
		return r.readAligned(p, at)
	}
	wanted := len(p)
	limit := min(int64(wanted), v.Size-at)
	sector := make([]byte, v.SectorSize)
	defer clear(sector)
	n := 0
	for int64(n) < limit {
		position := at + int64(n)
		logical := position - position%int64(v.SectorSize)
		start := int(position - logical)
		count := min(int(limit-int64(n)), v.SectorSize-start)
		physical := logical
		zero := false
		if logical < v.backup.size {
			physical = v.backup.start + logical
		} else {
			zero = logical >= v.backup.start && logical < v.backup.start+v.backup.size
			for _, area := range v.metadata {
				zero = zero || logical >= area.start && logical < area.start+area.size
			}

		}
		if zero {
			clear(p[n : n+count])
		} else {
			if _, err := v.source.ReadAt(sector, physical); err != nil {
				return n, err
			}
			encrypted, err := v.encryptedAt(physical)
			if err != nil {
				return n, err
			}
			if encrypted {
				plain, err := r.cipher.Decrypt(sector, physical)
				if err != nil {
					return n, err
				}
				copy(p[n:n+count], plain[start:start+count])
				clear(plain)
			} else {
				copy(p[n:n+count], sector[start:start+count])
			}
		}
		n += count
	}
	if n != wanted {
		return n, io.EOF
	}
	return n, nil
}

func (r *Reader) readAligned(p []byte, at int64) (int, error) {
	v := r.volume
	limit := min(int64(len(p)), v.Size-at)
	n := 0
	for int64(n) < limit {
		logical := at + int64(n)
		physical := logical
		end := at + limit
		zero := false
		if logical < v.backup.size {
			physical = v.backup.start + logical
			end = min(end, v.backup.size)
		} else {
			for _, area := range append([]region{v.backup}, v.metadata...) {
				if logical >= area.start && logical < area.start+area.size {
					zero = true
					end = min(end, area.start+area.size)
				} else if area.start > logical {
					end = min(end, area.start)
				}
			}
		}
		count := int(end - logical)
		dst := p[n : n+count]
		if zero {
			clear(dst)
		} else {
			if _, err := v.source.ReadAt(dst, physical); err != nil {
				clear(dst)
				return n, err
			}
			for sector := 0; sector < len(dst); sector += v.SectorSize {
				encrypted, err := v.encryptedAt(physical + int64(sector))
				if err != nil {
					clear(dst)
					return n, err
				}
				if encrypted {
					r.cipher.decryptInto(dst[sector:sector+v.SectorSize], dst[sector:sector+v.SectorSize], physical+int64(sector))
				}
			}
		}
		n += count
	}
	if n != len(p) {
		return n, io.EOF
	}
	return n, nil
}

func (v *Volume) encryptedAt(offset int64) (bool, error) {
	if !v.UsedSpaceOnly {
		return true, nil
	}
	for _, mapping := range v.eowMaps {
		if encrypted, ok := mapping.encrypted(offset); ok {
			return encrypted, nil
		}
	}
	return false, errors.New("used-space-only EOW map does not cover the requested sector")
}
