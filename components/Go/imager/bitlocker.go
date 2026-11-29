package imager

import (
	"context"
	"encoding/hex"
	"errors"
	"io"

	"geckofe/bitlocker"
)

// DecryptedSource rechecks metadata and the sector key before any output is created.
// Physical guards continue to use the whole physical disk's identity and size.
func DecryptedSource(ctx context.Context, source io.ReaderAt, q *Request) (io.ReaderAt, error) {
	b := q.BitLocker
	if b == nil {
		return source, nil
	}
	if b.Offset < 0 || b.Size <= 0 || b.Offset > q.Source.Size-b.Size {
		return nil, errors.New("BitLocker partition is outside the physical source")
	}
	key, err := hex.DecodeString(b.FVEK)
	b.FVEK = ""
	defer clear(key)
	if err != nil {
		return nil, errors.New("invalid BitLocker sector key")
	}
	partition, err := bitlocker.PartitionReader(source, b.Offset, b.Size, int(q.Source.SectorSize))
	if err != nil {
		return nil, err
	}
	v, err := bitlocker.Open(partition, b.Size)
	if err != nil {
		return nil, err
	}
	if v.Fingerprint != b.Fingerprint || v.SectorSize != int(q.Source.SectorSize) {
		return nil, errors.New("BitLocker volume metadata or sector geometry changed; unlock again")
	}
	// Unlock authenticates the reconstructed NTFS header. The FVEK path cannot
	// authenticate CCM; that distinction is recorded by the unlock UI.
	keys, err := v.Unlock(ctx, bitlocker.Credential{Type: "fvek", Text: hex.EncodeToString(key)})
	if err != nil {
		return nil, err
	}
	defer keys.Clear()
	b.Method = v.Method
	return v.Reader(keys.FVEK)
}
