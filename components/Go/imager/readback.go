package imager

import (
	"context"
	"errors"
	"fmt"
	"io"
	"unsafe"

	"geckofe/ewf"
)

// alignedBuffer returns a size-byte slice whose first element is aligned to
// align bytes. The garbage collector never moves heap allocations.
func alignedBuffer(size, align int) []byte {
	b := make([]byte, size+align)
	shift := (align - int(uintptr(unsafe.Pointer(&b[0]))%uintptr(align))) % align
	return b[shift : shift+size : shift+size]
}

func roundUp(n, align int64) int64 { return (n + align - 1) / align * align }

func verifyRaw(ctx context.Context, path string, size int64, progress func(int64) error) (digests ewf.Digests, runErr error) {
	f, err := openUncached(path)
	if err != nil {
		return ewf.Digests{}, err
	}
	defer func() { runErr = errors.Join(runErr, f.Close()) }()
	info, err := f.Stat()
	if err != nil {
		return ewf.Digests{}, err
	}
	if info.Size() != size {
		return ewf.Digests{}, fmt.Errorf("RAW image byte count differs from source")
	}
	align := int64(f.alignment())
	h := newHashes()
	p := alignedBuffer(4<<20, int(align))
	var total int64
	for total < size {
		if err := ctx.Err(); err != nil {
			return ewf.Digests{}, err
		}
		want := min(int64(len(p)), size-total)
		n, err := f.ReadAt(p[:roundUp(want, align)], total)
		if int64(n) < want {
			if err == nil || errors.Is(err, io.EOF) {
				err = io.ErrUnexpectedEOF
			}
			return ewf.Digests{}, err
		}
		h.write(p[:want])
		total += want
		if err := progress(total); err != nil {
			return ewf.Digests{}, err
		}
	}
	return h.sum(), nil
}
