package ewf

import (
	"bufio"
	"bytes"
	"compress/zlib"
	"context"
	"crypto/md5"
	"crypto/rand"
	"crypto/sha1"
	"crypto/sha256"
	"errors"
	"fmt"
	"hash"
	"hash/adler32"
	"io"
	"math"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"sync"
	"time"
)

type Compression int

const (
	Balanced Compression = iota
	Fast
	Best
	Uncompressed
)

// SegmentFile must exclusively own a newly created file. Sync must make writes
// durable; a writer never deletes partial evidence, even when Close fails. WriteAt
// fills in each sectors section's size once its chunks have been streamed.
type SegmentFile interface {
	io.WriteCloser
	io.WriterAt
	Sync() error
}

// segmentBuffer is the write buffer in front of each segment file.
const segmentBuffer = 1 << 20

type Options struct {
	BasePath    string
	Size        int64
	SectorSize  uint32
	SegmentSize int64 // zero means 8 GiB; use SingleFile to disable segmentation
	SingleFile  bool
	Compression Compression
	// Metadata values must not contain control characters; E01 headers cannot
	// represent tabs or line breaks, and values are never altered.
	Metadata Metadata
	// Acquired is the acquisition date recorded in the headers; zero means now.
	Acquired time.Time
	Recovery bool
	// Create is primarily for storage adapters and fault-injection tests.
	// A supplied callback must provide create-new, never truncate semantics.
	Create func(path string) (SegmentFile, error)
}

// Writer streams one source into an E01 segment chain. Segment 1 holds header2 (twice),
// header and volume; later segments start with data. Chunks are stored in groups of
// sectors + table + table2 of up to groupChunks chunks; the last segment ends with
// [error2,] digest, hash, done.
type Writer struct {
	mu       sync.Mutex
	ctx      context.Context
	opts     Options
	media    media
	header2  []byte // compressed
	header   []byte // compressed
	file     SegmentFile
	out      *bufio.Writer // buffers writes to file
	paths    []string
	position int64 // bytes written to the current segment, including buffered ones
	written  int64

	chunk      []byte   // the chunk being filled
	groupStart int64    // offset of the open group's sectors descriptor
	entries    []uint32 // table entries of the open group; none when no group is open
	deflate  *zlib.Writer
	deflated bytes.Buffer

	md5, sha1, sha256 hash.Hash
	hashes            io.Writer
	ranges            []SectorRange
	failure           error
	closed            bool
}

func NewWriter(ctx context.Context, options Options) (*Writer, error) {
	if ctx == nil {
		return nil, fmt.Errorf("nil context")
	}
	if err := ctx.Err(); err != nil {
		return nil, err
	}
	if options.BasePath == "" || strings.EqualFold(filepath.Ext(options.BasePath), ".E01") {
		return nil, fmt.Errorf("BasePath must be nonempty and omit the E01 extension")
	}
	if options.SectorSize == 0 {
		options.SectorSize = 512
	}
	m, err := newMedia(options.Size, options.SectorSize)
	if err != nil {
		return nil, err
	}
	if _, err := rand.Read(m.setID[:]); err != nil {
		return nil, fmt.Errorf("generate image identifier: %w", err)
	}
	if options.SegmentSize == 0 {
		options.SegmentSize = DefaultSegmentSize
	}
	if options.SegmentSize < MinimumSegmentSize {
		return nil, fmt.Errorf("segment size must be at least %d bytes", MinimumSegmentSize)
	}
	level := zlib.DefaultCompression
	switch options.Compression {
	case Balanced:
		m.compression = 1
	case Fast:
		level, m.compression = zlib.BestSpeed, 1
	case Best:
		level, m.compression = zlib.BestCompression, 2
	case Uncompressed:
	default:
		return nil, fmt.Errorf("invalid compression setting")
	}
	if err := validateMetadata(options.Metadata); err != nil {
		return nil, err
	}
	metadata := Metadata{"av": "GeckoFE Go EWF", "ov": runtime.GOOS + " " + runtime.GOARCH}
	for key, value := range options.Metadata {
		metadata[key] = value
	}
	if options.Acquired.IsZero() {
		options.Acquired = time.Now()
	}
	text2, text := headerSections(metadata, options.Acquired, m.compression)
	w := &Writer{
		ctx: ctx, opts: options, media: m,
		chunk: make([]byte, 0, ChunkSize), entries: make([]uint32, 0, min(groupChunks, 1024)),
		md5: md5.New(), sha1: sha1.New(), sha256: sha256.New(),
	}
	w.hashes = io.MultiWriter(w.md5, w.sha1, w.sha256)
	if w.header2, err = compress(text2, zlib.BestSpeed); err != nil {
		return nil, err
	}
	if w.header, err = compress(text, zlib.BestSpeed); err != nil {
		return nil, err
	}
	firstSegment := int64(fileHeaderSize + 4*descriptorSize + 2*len(w.header2) + len(w.header) + volumeSize)
	if !options.SingleFile && firstSegment+w.groupSize(ChunkSize+4)+finalReserve > options.SegmentSize {
		return nil, fmt.Errorf("metadata leaves insufficient space in the configured segment size")
	}
	if options.Create == nil {
		options.Create = func(path string) (SegmentFile, error) {
			return os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
		}
		w.opts.Create = options.Create
	}
	if w.deflate, err = zlib.NewWriterLevel(&w.deflated, level); err != nil {
		return nil, err
	}
	if err := w.startSegment(); err != nil {
		return nil, errors.Join(err, w.closeSegment())
	}
	return w, nil
}

// state is the error every operation reports once the writer has failed or closed.
func (w *Writer) state() error {
	switch {
	case w.failure != nil:
		return w.failure
	case w.closed:
		return ErrClosed
	}
	if err := w.ctx.Err(); err != nil {
		w.failure = err
	}
	return w.failure
}

// fail records the first error; later errors are consequences of it.
func (w *Writer) fail(err error) error {
	if w.failure == nil {
		w.failure = err
	}
	return w.failure
}

func (w *Writer) writeSection(kind string, payload []byte, terminal bool) error {
	if err := w.ctx.Err(); err != nil {
		return err
	}
	if !w.opts.SingleFile && w.position+descriptorSize+int64(len(payload)) > w.opts.SegmentSize {
		return fmt.Errorf("section %q exceeds segment size", kind)
	}
	if err := writeAll(w.out, sectionHeader(kind, w.position, int64(len(payload)), terminal)); err != nil {
		return err
	}
	if err := writeAll(w.out, payload); err != nil {
		return err
	}
	w.position += descriptorSize + int64(len(payload))
	return nil
}

func (w *Writer) startSegment() error {
	number := len(w.paths) + 1
	path, err := SegmentName(w.opts.BasePath, number)
	if err != nil {
		return err
	}
	file, err := w.opts.Create(path)
	if err != nil {
		return fmt.Errorf("create %s: %w", path, err)
	}
	if file == nil {
		return fmt.Errorf("create callback returned no segment file")
	}
	w.file, w.paths, w.position = file, append(w.paths, path), 0
	if w.out == nil {
		w.out = bufio.NewWriterSize(file, segmentBuffer)
	} else {
		w.out.Reset(file)
	}
	if err := writeAll(w.out, fileHeader(number)); err != nil {
		return err
	}
	w.position = fileHeaderSize
	if number > 1 {
		return w.writeSection("data", w.media.encode(), false)
	}
	for _, s := range []struct {
		kind    string
		payload []byte
	}{{"header2", w.header2}, {"header2", w.header2}, {"header", w.header}, {"volume", w.media.encode()}} {
		if err := w.writeSection(s.kind, s.payload, false); err != nil {
			return err
		}
	}
	return nil
}

func (w *Writer) closeSegment() error {
	if w.file == nil {
		return nil
	}
	// Buffered bytes go out first; the file is closed even when that fails.
	var flushed error
	if w.out != nil {
		flushed = w.out.Flush()
	}
	err := errors.Join(flushed, w.file.Sync(), w.file.Close())
	w.file = nil
	return err
}

func (w *Writer) Write(p []byte) (int, error) {
	w.mu.Lock()
	defer w.mu.Unlock()
	return w.write(p)
}

func (w *Writer) write(p []byte) (int, error) {
	if err := w.state(); err != nil {
		return 0, err
	}
	if int64(len(p)) > w.opts.Size-w.written {
		return 0, w.fail(fmt.Errorf("input exceeds declared source size"))
	}
	n := 0
	for len(p) > 0 {
		if err := w.ctx.Err(); err != nil {
			return n, w.fail(err)
		}
		take := min(len(p), ChunkSize-len(w.chunk))
		w.chunk = append(w.chunk, p[:take]...)
		w.hashes.Write(p[:take])
		w.written += int64(take)
		n += take
		p = p[take:]
		if len(w.chunk) == ChunkSize {
			if err := w.storeChunk(); err != nil {
				return n, w.fail(err)
			}
		}
	}
	return n, nil
}

// groupSize is the further space the group needs once a chunk of extra bytes joins it:
// the chunk, the table and its table2 mirror, and the sectors descriptor when no group
// is open yet (an open group's descriptor and chunks are already in w.position).
func (w *Writer) groupSize(extra int) int64 {
	table := int64(descriptorSize + tableHeaderSize + 4*(len(w.entries)+1) + 4)
	size := int64(extra) + 2*table
	if len(w.entries) == 0 {
		size += descriptorSize
	}
	return size
}

// encodeChunk returns the stored form of a chunk: zlib data when that is smaller,
// otherwise the raw bytes followed by their Adler-32.
func (w *Writer) encodeChunk(chunk []byte) ([]byte, bool, error) {
	if w.opts.Compression != Uncompressed {
		w.deflated.Reset()
		w.deflate.Reset(&w.deflated)
		if err := writeAll(w.deflate, chunk); err != nil {
			return nil, false, err
		}
		if err := w.deflate.Close(); err != nil {
			return nil, false, err
		}
		if w.deflated.Len() < len(chunk)+4 {
			return w.deflated.Bytes(), true, nil
		}
	}
	return le.AppendUint32(chunk, adler32.Checksum(chunk)), false, nil
}

func (w *Writer) storeChunk() error {
	// The final chunk of media that is not a whole number of chunks is stored at its real
	// length, as EnCase and libewf write it: FTK Imager reports a zero-padded final chunk
	// as bad blocks and its hashes then differ.
	chunk := make([]byte, len(w.chunk), len(w.chunk)+4)
	copy(chunk, w.chunk)
	stored, compressed, err := w.encodeChunk(chunk)
	if err != nil {
		return err
	}
	fits := func() bool {
		return w.opts.SingleFile || w.position+w.groupSize(len(stored))+finalReserve <= w.opts.SegmentSize
	}
	if len(w.entries) == groupChunks || !fits() {
		if err := w.flushGroup(); err != nil {
			return err
		}
	}
	if !fits() {
		if err := w.writeSection("next", nil, true); err != nil {
			return err
		}
		if err := w.closeSegment(); err != nil {
			return err
		}
		if err := w.startSegment(); err != nil {
			return err
		}
	}
	if len(w.entries) == 0 {
		// Open a group: its sectors descriptor is written now and given its size when
		// the group is flushed.
		w.groupStart = w.position
		if err := writeAll(w.out, sectionHeader("sectors", w.position, 0, false)); err != nil {
			return err
		}
		w.position += descriptorSize
	}
	// Table entries are offsets from the start of the sectors payload (the table's base).
	entry := uint32(w.position - (w.groupStart + descriptorSize))
	if compressed {
		entry |= 1 << 31
	}
	if err := writeAll(w.out, stored); err != nil {
		return err
	}
	w.position += int64(len(stored))
	w.entries = append(w.entries, entry)
	w.chunk = w.chunk[:0]
	return nil
}

// flushGroup completes the open group: it fills in the sectors descriptor, whose chunks
// have been streamed after it, then writes the table and the table2 mirror.
func (w *Writer) flushGroup() error {
	if len(w.entries) == 0 {
		return nil
	}
	base := uint64(w.groupStart + descriptorSize)
	if err := w.out.Flush(); err != nil {
		return err
	}
	descriptor := sectionHeader("sectors", w.groupStart, w.position-int64(base), false)
	if n, err := w.file.WriteAt(descriptor, w.groupStart); err != nil || n != len(descriptor) {
		return errors.Join(fmt.Errorf("complete sectors section at %d: wrote %d of %d bytes", w.groupStart, n, len(descriptor)), err)
	}
	table := make([]byte, tableHeaderSize, tableHeaderSize+4*len(w.entries)+4)
	le.PutUint32(table[0:], uint32(len(w.entries)))
	le.PutUint64(table[8:], base)
	seal(table)
	for _, entry := range w.entries {
		table = le.AppendUint32(table, entry)
	}
	table = le.AppendUint32(table, adler32.Checksum(table[tableHeaderSize:]))
	for _, kind := range []string{"table", "table2"} {
		if err := w.writeSection(kind, table, false); err != nil {
			return err
		}
	}
	w.entries = w.entries[:0]
	return nil
}

// WriteRecoveredSectors explicitly substitutes zeros at the current logical
// sector boundary and records the affected range. Acquisition owns retries.
// Returned bytes are substituted data, never known source data.
func (w *Writer) WriteRecoveredSectors(count uint64) (int64, error) {
	w.mu.Lock()
	defer w.mu.Unlock()
	if err := w.state(); err != nil {
		return 0, err
	}
	sector := int64(w.opts.SectorSize)
	start := uint64(w.written / sector)
	if !w.opts.Recovery || count == 0 || w.written%sector != 0 || count > uint64((w.opts.Size-w.written)/sector) ||
		start+count-1 > math.MaxUint32 {
		return 0, w.fail(fmt.Errorf("invalid or disabled recovery range"))
	}
	if n := len(w.ranges); n > 0 && w.ranges[n-1].Start+w.ranges[n-1].Count == start {
		if w.ranges[n-1].Count+count > math.MaxUint32 {
			return 0, w.fail(fmt.Errorf("merged recovery range exceeds EWF1 capacity"))
		}
		w.ranges[n-1].Count += count
	} else if n == MaxRecoveryRanges {
		return 0, w.fail(fmt.Errorf("recovery exceeds %d disjoint ranges", MaxRecoveryRanges))
	} else {
		w.ranges = append(w.ranges, SectorRange{start, count})
	}
	var zeros [ChunkSize]byte
	var total int64
	for remaining := int64(count) * sector; remaining > 0; {
		n, err := w.write(zeros[:min(remaining, ChunkSize)])
		total += int64(n)
		remaining -= int64(n)
		if err != nil {
			return total, err
		}
	}
	return total, nil
}

// Close writes the final sections and makes every segment durable.
func (w *Writer) Close() error {
	w.mu.Lock()
	defer w.mu.Unlock()
	if w.closed {
		return w.failure
	}
	if w.state() == nil {
		if w.written != w.opts.Size {
			w.fail(fmt.Errorf("incomplete source: received %d of %d bytes", w.written, w.opts.Size))
		} else if err := w.finish(); err != nil {
			w.fail(err)
		}
	}
	w.failure = errors.Join(w.failure, w.closeSegment())
	w.closed = true
	return w.failure
}

// Abort closes files without writing final hashes or a done section.
func (w *Writer) Abort() error {
	w.mu.Lock()
	defer w.mu.Unlock()
	if w.closed {
		return w.failure
	}
	w.fail(ErrAborted)
	w.failure = errors.Join(w.failure, w.closeSegment())
	w.closed = true
	return w.failure
}

func (w *Writer) finish() error {
	if len(w.chunk) > 0 {
		if err := w.storeChunk(); err != nil {
			return err
		}
	}
	if err := w.flushGroup(); err != nil {
		return err
	}
	if len(w.ranges) > 0 {
		p := make([]byte, errorHeaderSize, errorHeaderSize+8*len(w.ranges)+4)
		le.PutUint32(p, uint32(len(w.ranges)))
		seal(p)
		for _, r := range w.ranges {
			p = le.AppendUint32(le.AppendUint32(p, uint32(r.Start)), uint32(r.Count))
		}
		p = le.AppendUint32(p, adler32.Checksum(p[errorHeaderSize:]))
		if err := w.writeSection("error2", p, false); err != nil {
			return err
		}
	}
	md5Sum, sha1Sum := w.md5.Sum(nil), w.sha1.Sum(nil)
	digest := make([]byte, digestSize)
	copy(digest, md5Sum)
	copy(digest[16:], sha1Sum)
	if err := w.writeSection("digest", seal(digest), false); err != nil {
		return err
	}
	legacy := make([]byte, hashSize)
	copy(legacy, md5Sum)
	if err := w.writeSection("hash", seal(legacy), false); err != nil {
		return err
	}
	return w.writeSection("done", nil, true)
}

func (w *Writer) Paths() []string {
	w.mu.Lock()
	defer w.mu.Unlock()
	return append([]string(nil), w.paths...)
}

type WriteResult struct {
	Bytes         int64
	Digests       Digests // acquired stream; includes explicit recovery substitution
	Recovery      []SectorRange
	HasReadErrors bool
}

// Result is available only after successful durable finalization. Its digests
// cover every byte written, including substituted sectors. It does not claim
// verification: reopen the files and call Reader.Verify independently.
func (w *Writer) Result() (WriteResult, error) {
	w.mu.Lock()
	defer w.mu.Unlock()
	if w.failure != nil {
		return WriteResult{}, w.failure
	}
	if !w.closed {
		return WriteResult{}, fmt.Errorf("image has not been finalized")
	}
	return WriteResult{
		Bytes:    w.written,
		Digests:  Digests{fmt.Sprintf("%x", w.md5.Sum(nil)), fmt.Sprintf("%x", w.sha1.Sum(nil)), fmt.Sprintf("%x", w.sha256.Sum(nil))},
		Recovery: append([]SectorRange(nil), w.ranges...), HasReadErrors: len(w.ranges) != 0,
	}, nil
}
