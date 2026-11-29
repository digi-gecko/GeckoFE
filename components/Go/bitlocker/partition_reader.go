package bitlocker

import (
	"errors"
	"io"
	"math"
)

// PartitionReader bounds access to one partition and reads whole sectors from
// raw Windows devices, even when a metadata field is smaller than one sector.
func PartitionReader(source io.ReaderAt, offset, size int64, sectorSize int) (io.ReaderAt, error) {
	if source == nil || (sectorSize != 512 && sectorSize != 4096) ||
		offset < 0 || size <= 0 || offset%int64(sectorSize) != 0 ||
		size%int64(sectorSize) != 0 || offset > math.MaxInt64-size {
		return nil, errors.New("invalid BitLocker partition reader geometry")
	}
	return &partitionReader{io.NewSectionReader(source, offset, size), size, int64(sectorSize)}, nil
}

type partitionReader struct {
	source io.ReaderAt
	size   int64
	sector int64
}

func (r *partitionReader) ReadAt(p []byte, at int64) (int, error) {
	if at < 0 {
		return 0, errors.New("negative partition read offset")
	}
	if len(p) == 0 {
		return 0, nil
	}
	if at >= r.size {
		return 0, io.EOF
	}
	count := min(int64(len(p)), r.size-at)
	start := at - at%r.sector
	end := at + count
	if tail := end % r.sector; tail != 0 {
		end += r.sector - tail
	}
	if start == at && end-at == int64(len(p)) {
		return r.source.ReadAt(p, at)
	}
	buffer := make([]byte, int(end-start))
	defer clear(buffer)
	n, err := r.source.ReadAt(buffer, start)
	if err != nil {
		return 0, err
	}
	if n != len(buffer) {
		return 0, io.ErrUnexpectedEOF
	}
	copy(p, buffer[at-start:at-start+count])
	if count != int64(len(p)) {
		return int(count), io.EOF
	}
	return int(count), nil
}
