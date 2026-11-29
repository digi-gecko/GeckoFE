// Package ewf writes and verifies physical EWF1 (E01) images in the EnCase 6 layout.
//
// A segment file is a 13-byte file header followed by a chain of sections. Each section
// starts with a 76-byte descriptor (type, offset of the next section, section size,
// Adler-32 checksum). Field offsets below follow the published EWF format description.
package ewf

import (
	"bytes"
	"compress/zlib"
	"encoding/binary"
	"errors"
	"fmt"
	"hash/adler32"
	"io"
	"math"
)

const (
	ChunkSize          = 32768
	DefaultSegmentSize = int64(8 << 30)
	MinimumSegmentSize = int64(128 << 10)
	// MaxRecoveryRanges is the number of disjoint substituted-sector ranges one
	// error2 section can record.
	MaxRecoveryRanges = 4096

	fileHeaderSize    = 13
	descriptorSize    = 76
	volumeSize        = 1052 // volume and data payloads
	digestSize        = 80
	hashSize          = 36
	tableHeaderSize   = 24
	errorHeaderSize   = 520
	maxTableEntries   = 16375
	maxMetadata       = 1 << 20
	finalReserve      = 40 << 10 // room kept for error2, digest, hash and done
	lastSegmentNumber = 99 + 22*26*26
)

// groupChunks is the most chunks in one sectors/table group: a full EnCase/libewf table.
// The writer streams each group's chunks to the file, so this does not bound its memory.
// 64-chunk groups (before 2026-11-25) made a 512 GB image about 245,000 groups, which
// X-Ways could not read to the end ("terminating section missing"). Tests may lower it.
var groupChunks = maxTableEntries

var (
	ErrClosed    = errors.New("EWF writer is closed")
	ErrAborted   = errors.New("EWF writer was aborted")
	ErrIntegrity = errors.New("EWF integrity check failed")

	evfSignature = [8]byte{'E', 'V', 'F', 0x09, 0x0d, 0x0a, 0xff, 0x00}
	le           = binary.LittleEndian
)

// SectorRange identifies logical sectors substituted during recovery, not byte offsets.
type SectorRange struct {
	Start uint64
	Count uint64
}

type Digests struct {
	MD5    string
	SHA1   string
	SHA256 string
}

// media is the content of the volume section (and of the data section that repeats it).
type media struct {
	chunks          uint32
	sectorsPerChunk uint32
	bytesPerSector  uint32
	sectors         uint64
	compression     uint8 // 0 none, 1 fast, 2 best
	granularity     uint32
	setID           [16]byte
}

const (
	mediaFixedDisk     = 0x01
	mediaFlagImage     = 0x01
	mediaFlagPhysical  = 0x02
	offMediaType       = 0
	offChunkCount      = 4
	offSectorsPerChunk = 8
	offBytesPerSector  = 12
	offSectorCount     = 16
	offMediaFlags      = 36
	offCompression     = 52
	offGranularity     = 56
	offSetID           = 64
)

func (m media) encode() []byte {
	p := make([]byte, volumeSize)
	p[offMediaType] = mediaFixedDisk
	le.PutUint32(p[offChunkCount:], m.chunks)
	le.PutUint32(p[offSectorsPerChunk:], m.sectorsPerChunk)
	le.PutUint32(p[offBytesPerSector:], m.bytesPerSector)
	le.PutUint64(p[offSectorCount:], m.sectors)
	p[offMediaFlags] = mediaFlagImage | mediaFlagPhysical
	p[offCompression] = m.compression
	le.PutUint32(p[offGranularity:], m.granularity)
	copy(p[offSetID:], m.setID[:])
	return seal(p)
}

func decodeMedia(p []byte) (media, error) {
	if len(p) != volumeSize {
		return media{}, fmt.Errorf("unsupported EWF volume layout")
	}
	if err := check(p); err != nil {
		return media{}, err
	}
	m := media{
		chunks:          le.Uint32(p[offChunkCount:]),
		sectorsPerChunk: le.Uint32(p[offSectorsPerChunk:]),
		bytesPerSector:  le.Uint32(p[offBytesPerSector:]),
		sectors:         le.Uint64(p[offSectorCount:]),
		compression:     p[offCompression],
		granularity:     le.Uint32(p[offGranularity:]),
	}
	copy(m.setID[:], p[offSetID:])
	return m, nil
}

// sameImage reports whether two volume records describe the same acquisition.
func (m media) sameImage(o media) bool {
	return m.chunks == o.chunks && m.sectorsPerChunk == o.sectorsPerChunk &&
		m.bytesPerSector == o.bytesPerSector && m.sectors == o.sectors && m.setID == o.setID
}

func newMedia(size int64, sectorSize uint32) (media, error) {
	if size <= 0 || (sectorSize != 512 && sectorSize != 4096) || size%int64(sectorSize) != 0 {
		return media{}, fmt.Errorf("positive source size must align to a 512- or 4096-byte logical sector")
	}
	chunks := (uint64(size) + ChunkSize - 1) / ChunkSize
	if chunks > math.MaxUint32 {
		return media{}, fmt.Errorf("source exceeds EWF1 chunk-count capacity")
	}
	perChunk := uint32(ChunkSize) / sectorSize
	return media{
		chunks: uint32(chunks), sectorsPerChunk: perChunk, bytesPerSector: sectorSize,
		sectors: uint64(size) / uint64(sectorSize), granularity: perChunk,
	}, nil
}

// seal stores the Adler-32 of everything before the last four bytes in those bytes.
func seal(p []byte) []byte {
	le.PutUint32(p[len(p)-4:], adler32.Checksum(p[:len(p)-4]))
	return p
}

// check verifies a block sealed by seal.
func check(p []byte) error {
	if len(p) < 4 || le.Uint32(p[len(p)-4:]) != adler32.Checksum(p[:len(p)-4]) {
		return fmt.Errorf("%w: Adler-32 checksum", ErrIntegrity)
	}
	return nil
}

// Descriptor fields.
const (
	offNextSection = 16
	offSectionSize = 24
)

// sectionHeader builds a descriptor. A terminal section (next, done) points at itself.
func sectionHeader(kind string, at, payload int64, terminal bool) []byte {
	p := make([]byte, descriptorSize)
	copy(p[:16], kind)
	next := at + descriptorSize + payload
	if terminal {
		next = at
	}
	le.PutUint64(p[offNextSection:], uint64(next))
	le.PutUint64(p[offSectionSize:], uint64(descriptorSize+payload))
	return seal(p)
}

func fileHeader(segment int) []byte {
	p := make([]byte, fileHeaderSize)
	copy(p, evfSignature[:])
	p[8] = 1 // start of fields
	le.PutUint16(p[9:], uint16(segment))
	return p
}

func writeAll(w io.Writer, p []byte) error {
	n, err := w.Write(p)
	if err == nil && n != len(p) {
		err = io.ErrShortWrite
	}
	return err
}

func compress(p []byte, level int) ([]byte, error) {
	var b bytes.Buffer
	z, err := zlib.NewWriterLevel(&b, level)
	if err != nil {
		return nil, err
	}
	if err := writeAll(z, p); err != nil {
		return nil, errors.Join(err, z.Close())
	}
	if err := z.Close(); err != nil {
		return nil, err
	}
	return b.Bytes(), nil
}

// decompress inflates p, refusing output longer than limit.
func decompress(p []byte, limit int) ([]byte, error) {
	z, err := zlib.NewReader(bytes.NewReader(p))
	if err != nil {
		return nil, err
	}
	out, readErr := io.ReadAll(io.LimitReader(z, int64(limit)+1))
	if err := errors.Join(readErr, z.Close()); err != nil {
		return nil, err
	}
	if len(out) > limit {
		return nil, fmt.Errorf("decompressed data exceeds %d bytes", limit)
	}
	return out, nil
}

// SegmentName returns the file name of a segment: .E01 to .E99, then .EAA to .ZZZ.
func SegmentName(base string, number int) (string, error) {
	switch {
	case number >= 1 && number <= 99:
		return fmt.Sprintf("%s.E%02d", base, number), nil
	case number > 99 && number <= lastSegmentNumber:
		n := number - 100
		extension := []byte{'E' + byte(n/676), 'A' + byte(n/26%26), 'A' + byte(n%26)}
		return base + "." + string(extension), nil
	default:
		return "", fmt.Errorf("EWF1 segment number out of range: %d", number)
	}
}
