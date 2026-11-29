package ewf

import (
	"bytes"
	"context"
	"crypto/md5"
	"crypto/sha1"
	"crypto/sha256"
	"errors"
	"fmt"
	"hash"
	"io"
	"io/fs"
	"math"
	"os"
	"path/filepath"
	"sort"
	"strings"
	"sync"
	"sync/atomic"
)

// chunkGroup locates one sectors section and its table.
type chunkGroup struct {
	file      int
	start     uint64 // index of the group's first chunk in the image
	count     uint32
	table     int64 // offset of the table payload
	base      uint64
	dataStart int64
	dataEnd   int64
}

// SegmentReader is an open segment file; *os.File satisfies it.
type SegmentReader interface {
	io.ReaderAt
	io.Closer
	Stat() (fs.FileInfo, error)
}

// ReadOptions configures how segment files are opened.
type ReadOptions struct {
	// Open opens one segment for reading; nil means os.Open. Read-back
	// verification supplies an opener that bypasses the operating-system cache.
	Open func(path string) (SegmentReader, error)
}

// Reader reads the E01 layout this package writes. Every descriptor, table, mirror and
// checksum is validated when the image is opened; chunk payloads are checked as read.
type Reader struct {
	files    []SegmentReader
	groups   []chunkGroup
	media    media
	metadata Metadata
	ranges   []SectorRange
	stored   Digests
	size     int64
	position int64
	mu       sync.Mutex
	closed   atomic.Bool
}

// Open opens a complete EWF1 segment chain starting at an E01 file. EWF2, logical
// images and layouts without sectors sections are rejected.
func Open(path string) (*Reader, error) {
	return OpenContext(context.Background(), path, ReadOptions{})
}

// OpenContext is Open with cancellation and a custom segment opener. Each
// segment stays open until Close.
func OpenContext(ctx context.Context, path string, options ReadOptions) (reader *Reader, err error) {
	if ctx == nil {
		return nil, fmt.Errorf("nil context")
	}
	if !strings.EqualFold(filepath.Ext(path), ".E01") {
		return nil, fmt.Errorf("open the first .E01 segment")
	}
	if options.Open == nil {
		options.Open = func(path string) (SegmentReader, error) { return os.Open(path) }
	}
	r := &Reader{}
	defer func() {
		if err != nil {
			err = errors.Join(err, r.Close())
		}
	}()
	chain := chainState{base: strings.TrimSuffix(path, filepath.Ext(path))}
	for number := 1; !chain.done; number++ {
		if err := ctx.Err(); err != nil {
			return nil, err
		}
		name := path
		if number > 1 {
			if name, err = SegmentName(chain.base, number); err != nil {
				return nil, err
			}
		}
		f, err := options.Open(name)
		if err != nil {
			return nil, err
		}
		r.files = append(r.files, f)
		if err := r.readSegment(ctx, &chain, f, number); err != nil {
			return nil, fmt.Errorf("%s: %w", name, err)
		}
	}
	if err := r.finishChain(&chain); err != nil {
		return nil, err
	}
	return r, nil
}

// chainState carries what spans segments while they are read.
type chainState struct {
	base     string
	done     bool
	hasMedia bool
	chunks   uint64
	header2  Metadata
	header   Metadata
}

// segmentState carries what must pair up within one segment.
type segmentState struct {
	number    int
	size      int64
	hasMedia  bool
	sectors   *section // a sectors section waiting for its table
	lastTable []byte   // a table waiting for its table2 mirror
}

type section struct {
	kind    string
	offset  int64
	payload int64
	length  int64
	next    int64
}

func readDescriptor(f io.ReaderAt, at, size int64) (section, error) {
	if at < fileHeaderSize || at > size-descriptorSize {
		return section{}, io.ErrUnexpectedEOF
	}
	p := make([]byte, descriptorSize)
	if _, err := f.ReadAt(p, at); err != nil {
		return section{}, err
	}
	if err := check(p); err != nil {
		return section{}, err
	}
	total, next := le.Uint64(p[offSectionSize:]), le.Uint64(p[offNextSection:])
	if total < descriptorSize || total > uint64(size-at) || next > uint64(size) {
		return section{}, fmt.Errorf("invalid section bounds at %d", at)
	}
	return section{
		kind: string(bytes.TrimRight(p[:16], "\x00")), offset: at,
		payload: at + descriptorSize, length: int64(total) - descriptorSize, next: int64(next),
	}, nil
}

func readPayload(f io.ReaderAt, s section, limit int) ([]byte, error) {
	if s.length > int64(limit) {
		return nil, fmt.Errorf("section %q exceeds supported payload limit", s.kind)
	}
	p := make([]byte, s.length)
	_, err := f.ReadAt(p, s.payload)
	return p, err
}

func (r *Reader) readSegment(ctx context.Context, chain *chainState, f SegmentReader, number int) error {
	info, err := f.Stat()
	if err != nil {
		return err
	}
	header := make([]byte, fileHeaderSize)
	if _, err := f.ReadAt(header, 0); err != nil {
		return err
	}
	if !bytes.Equal(header[:8], evfSignature[:]) || header[8] != 1 || le.Uint16(header[9:]) != uint16(number) {
		return fmt.Errorf("invalid EWF1 signature or segment number")
	}
	seg := segmentState{number: number, size: info.Size()}
	for at := int64(fileHeaderSize); ; {
		if err := ctx.Err(); err != nil {
			return err
		}
		s, err := readDescriptor(f, at, seg.size)
		if err != nil {
			return err
		}
		if seg.lastTable != nil && s.kind != "table2" {
			return fmt.Errorf("missing table2 mirror")
		}
		switch s.kind {
		case "next", "done":
			return r.endSegment(chain, &seg, s)
		case "header", "header2":
			err = r.readMetadata(chain, &seg, f, s)
		case "volume", "data":
			err = r.readMedia(chain, &seg, f, s)
		case "sectors":
			if seg.sectors != nil {
				return fmt.Errorf("sectors section without matching table")
			}
			seg.sectors = &s
		case "table":
			err = r.readTable(chain, &seg, f, s)
		case "table2":
			err = readMirror(&seg, f, s)
		case "error2":
			err = r.readErrors(f, s)
		case "digest", "hash":
			err = r.readDigest(f, s)
		default:
			return fmt.Errorf("unsupported EWF section %q", s.kind)
		}
		if err != nil {
			return err
		}
		if s.next != s.payload+s.length || s.next <= at {
			return fmt.Errorf("invalid section chain at %d", at)
		}
		at = s.next
	}
}

func (r *Reader) endSegment(chain *chainState, seg *segmentState, s section) error {
	if seg.sectors != nil || seg.lastTable != nil || s.length != 0 || s.next != s.offset ||
		s.payload != seg.size || !seg.hasMedia {
		return fmt.Errorf("invalid terminal section or incomplete segment")
	}
	if s.kind == "next" {
		return nil
	}
	chain.done = true
	// A done section must end the chain: a further segment means mixed acquisitions.
	if next, err := SegmentName(chain.base, seg.number+1); err == nil {
		if _, err := os.Stat(next); err == nil {
			return fmt.Errorf("unexpected extra segment %s after done", next)
		} else if !errors.Is(err, os.ErrNotExist) {
			return err
		}
	}
	return nil
}

func (r *Reader) readMetadata(chain *chainState, seg *segmentState, f io.ReaderAt, s section) error {
	if seg.number != 1 {
		return fmt.Errorf("unexpected metadata in continuation segment")
	}
	p, err := readPayload(f, s, maxMetadata)
	if err != nil {
		return err
	}
	text, err := decompress(p, maxMetadata)
	if err != nil {
		return err
	}
	m, err := parseHeader(text)
	if err != nil {
		return err
	}
	if s.kind == "header2" {
		chain.header2 = m
	} else {
		chain.header = m
	}
	return nil
}

func (r *Reader) readMedia(chain *chainState, seg *segmentState, f io.ReaderAt, s section) error {
	p, err := readPayload(f, s, volumeSize)
	if err != nil {
		return err
	}
	m, err := decodeMedia(p)
	if err != nil {
		return err
	}
	if chain.hasMedia && !r.media.sameImage(m) {
		return fmt.Errorf("segment geometry differs")
	}
	r.media, chain.hasMedia, seg.hasMedia = m, true, true
	return nil
}

func (r *Reader) readTable(chain *chainState, seg *segmentState, f io.ReaderAt, s section) error {
	data := seg.sectors
	if data == nil || data.payload+data.length != s.offset {
		return fmt.Errorf("unsupported or invalid chunk-group layout")
	}
	p, err := readPayload(f, s, tableHeaderSize+4*maxTableEntries+4)
	if err != nil {
		return err
	}
	if len(p) < tableHeaderSize+8 {
		return fmt.Errorf("truncated chunk table")
	}
	count, base := le.Uint32(p), le.Uint64(p[8:])
	if count == 0 || count > maxTableEntries || len(p) != tableHeaderSize+4*int(count)+4 {
		return fmt.Errorf("invalid chunk table entry count")
	}
	if err := check(p[:tableHeaderSize]); err != nil {
		return err
	}
	if err := check(p[tableHeaderSize:]); err != nil {
		return fmt.Errorf("%w: chunk table entries", ErrIntegrity)
	}
	group := chunkGroup{
		file: len(r.files) - 1, start: chain.chunks, count: count, table: s.payload,
		base: base, dataStart: data.payload, dataEnd: data.payload + data.length,
	}
	for i := uint32(0); i < count; i++ {
		if _, _, err := group.bounds(p[tableHeaderSize:], i); err != nil {
			return err
		}
	}
	r.groups = append(r.groups, group)
	chain.chunks += uint64(count)
	seg.sectors, seg.lastTable = nil, p
	return nil
}

// bounds returns the file range of chunk i from the group's table entries.
func (g chunkGroup) bounds(entries []byte, i uint32) (start, end uint64, err error) {
	start = g.base + uint64(le.Uint32(entries[4*i:])&0x7fffffff)
	end = uint64(g.dataEnd)
	if i+1 < g.count {
		end = g.base + uint64(le.Uint32(entries[4*i+4:])&0x7fffffff)
	}
	if start < g.base || start < uint64(g.dataStart) || start >= end || end > uint64(g.dataEnd) || end-start > ChunkSize+512 {
		return 0, 0, fmt.Errorf("invalid chunk offset/length")
	}
	return start, end, nil
}

func readMirror(seg *segmentState, f io.ReaderAt, s section) error {
	if seg.lastTable == nil {
		return fmt.Errorf("table2 without table")
	}
	p, err := readPayload(f, s, len(seg.lastTable))
	if err != nil {
		return err
	}
	if !bytes.Equal(p, seg.lastTable) {
		return fmt.Errorf("%w: table mirror differs", ErrIntegrity)
	}
	seg.lastTable = nil
	return nil
}

func (r *Reader) readDigest(f io.ReaderAt, s section) error {
	size := digestSize
	if s.kind == "hash" {
		size = hashSize
	}
	p, err := readPayload(f, s, size)
	if err != nil {
		return err
	}
	if len(p) != size {
		return fmt.Errorf("invalid %s section size", s.kind)
	}
	if err := check(p); err != nil {
		return err
	}
	md5Value := fmt.Sprintf("%x", p[:16])
	if r.stored.MD5 != "" && r.stored.MD5 != md5Value {
		return fmt.Errorf("hash and digest disagree")
	}
	r.stored.MD5 = md5Value
	if s.kind == "digest" {
		sha1Value := fmt.Sprintf("%x", p[16:36])
		if r.stored.SHA1 != "" && r.stored.SHA1 != sha1Value {
			return fmt.Errorf("inconsistent digest sections")
		}
		r.stored.SHA1 = sha1Value
	}
	return nil
}

func (r *Reader) readErrors(f io.ReaderAt, s section) error {
	p, err := readPayload(f, s, errorHeaderSize+8*MaxRecoveryRanges+4)
	if err != nil {
		return err
	}
	if len(p) < errorHeaderSize+4 {
		return fmt.Errorf("truncated error2 section")
	}
	count := le.Uint32(p)
	if count == 0 || count > MaxRecoveryRanges || len(p) != errorHeaderSize+8*int(count)+4 ||
		len(r.ranges)+int(count) > MaxRecoveryRanges {
		return fmt.Errorf("invalid error2 range count")
	}
	if err := check(p[:errorHeaderSize]); err != nil {
		return err
	}
	if err := check(p[errorHeaderSize:]); err != nil {
		return fmt.Errorf("%w: error2 entries", ErrIntegrity)
	}
	for at := errorHeaderSize; at < len(p)-4; at += 8 {
		r.ranges = append(r.ranges, SectorRange{uint64(le.Uint32(p[at:])), uint64(le.Uint32(p[at+4:]))})
	}
	return nil
}

// finishChain checks what only the whole chain can show: geometry, completeness, digests.
func (r *Reader) finishChain(chain *chainState) error {
	sector := uint64(r.media.bytesPerSector)
	if (sector != 512 && sector != 4096) || r.media.sectorsPerChunk != ChunkSize/uint32(sector) ||
		r.media.sectors == 0 || r.media.sectors > math.MaxInt64/sector {
		return fmt.Errorf("invalid or unsupported media geometry")
	}
	r.size = int64(r.media.sectors * sector)
	want := (uint64(r.size) + ChunkSize - 1) / ChunkSize
	if chain.chunks != want || uint64(r.media.chunks) != want {
		return fmt.Errorf("incomplete image: %d chunks, expected %d", chain.chunks, want)
	}
	if r.stored.MD5 == "" || r.stored.SHA1 == "" {
		return fmt.Errorf("complete MD5/SHA-1 acquisition digests are required")
	}
	for i, v := range r.ranges {
		if v.Count == 0 || v.Start >= r.media.sectors || v.Count > r.media.sectors-v.Start ||
			(i > 0 && r.ranges[i-1].Start+r.ranges[i-1].Count > v.Start) {
			return fmt.Errorf("invalid or unordered recovery sector ranges")
		}
	}
	// header2 holds the exact Unicode values; the ASCII header is the fallback.
	r.metadata = chain.header2
	if r.metadata == nil {
		r.metadata = chain.header
	}
	if r.metadata == nil {
		r.metadata = Metadata{}
	}
	return nil
}

func (r *Reader) readChunk(index uint64) ([]byte, error) {
	if r.closed.Load() {
		return nil, ErrClosed
	}
	i := sort.Search(len(r.groups), func(i int) bool { return r.groups[i].start+uint64(r.groups[i].count) > index })
	if i == len(r.groups) {
		return nil, io.EOF
	}
	g := r.groups[i]
	f := r.files[g.file]
	local := uint32(index - g.start)
	// Read this entry and, unless it is the last, the next one, which bounds it.
	entries := make([]byte, 8)
	if local+1 == g.count {
		entries = entries[:4]
	}
	if _, err := f.ReadAt(entries, g.table+tableHeaderSize+int64(local)*4); err != nil {
		return nil, err
	}
	window := g
	window.count = min(g.count-local, 2)
	start, end, err := window.bounds(entries, 0)
	if err != nil {
		return nil, fmt.Errorf("invalid chunk bounds during read")
	}
	p := make([]byte, end-start)
	if _, err := f.ReadAt(p, int64(start)); err != nil {
		return nil, err
	}
	if le.Uint32(entries)>>31 == 1 {
		if p, err = decompress(p, ChunkSize); err != nil {
			return nil, fmt.Errorf("chunk %d: %w", index, err)
		}
	} else {
		if err := check(p); err != nil {
			return nil, err
		}
		p = p[:len(p)-4]
	}
	expected := min(int64(ChunkSize), r.size-int64(index)*ChunkSize)
	if int64(len(p)) != expected && len(p) != ChunkSize {
		return nil, fmt.Errorf("invalid decoded chunk length")
	}
	return p[:expected], nil
}

func (r *Reader) ReadAt(p []byte, off int64) (int, error) {
	if r.closed.Load() {
		return 0, ErrClosed
	}
	if off < 0 {
		return 0, fmt.Errorf("negative read offset")
	}
	if len(p) == 0 {
		return 0, nil
	}
	if off >= r.size {
		return 0, io.EOF
	}
	n := 0
	for n < len(p) && off < r.size {
		chunk, err := r.readChunk(uint64(off / ChunkSize))
		if err != nil {
			return n, err
		}
		copied := copy(p[n:], chunk[off%ChunkSize:])
		n += copied
		off += int64(copied)
	}
	if n < len(p) {
		return n, io.EOF
	}
	return n, nil
}

func (r *Reader) Read(p []byte) (int, error) {
	r.mu.Lock()
	defer r.mu.Unlock()
	n, err := r.ReadAt(p, r.position)
	r.position += int64(n)
	return n, err
}

func (r *Reader) Seek(offset int64, whence int) (int64, error) {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.closed.Load() {
		return 0, ErrClosed
	}
	var base int64
	switch whence {
	case io.SeekStart:
	case io.SeekCurrent:
		base = r.position
	case io.SeekEnd:
		base = r.size
	default:
		return 0, fmt.Errorf("invalid seek origin")
	}
	if (offset > 0 && base > math.MaxInt64-offset) || (offset < 0 && offset < -base) {
		return 0, fmt.Errorf("invalid seek offset")
	}
	r.position = base + offset
	return r.position, nil
}

// Close releases every segment file. Reads must not be in flight.
func (r *Reader) Close() error {
	if r.closed.Swap(true) {
		return nil
	}
	var err error
	for _, f := range r.files {
		err = errors.Join(err, f.Close())
	}
	return err
}

// StoredDigests are the MD5 and SHA-1 recorded in the image at acquisition (SHA-256 if present).
func (r *Reader) StoredDigests() Digests { return r.stored }

func (r *Reader) Size() int64                   { return r.size }
func (r *Reader) SectorSize() uint32            { return r.media.bytesPerSector }
func (r *Reader) RecoveryRanges() []SectorRange { return append([]SectorRange(nil), r.ranges...) }
func (r *Reader) Metadata() Metadata {
	m := Metadata{}
	for k, v := range r.metadata {
		m[k] = v
	}
	return m
}

type Verification struct {
	Bytes             int64
	Digests           Digests
	ContainerVerified bool
	SourceMatched     bool
	HasReadErrors     bool
}

// verifyBatch is how many chunks verification decodes together (4 MiB of media); a
// variable so tests can exercise several batches with small images.
var verifyBatch = 128

// Verify decodes every chunk and hashes the media in order. workers is 1..32
// decoding goroutines; at most two batches of verifyBatch chunks are held while the
// next batch is decoded and the current one hashed (MD5, SHA-1 and SHA-256 in
// parallel). Expected digests must come from acquisition, not the image itself,
// to establish a source match.
func (r *Reader) Verify(ctx context.Context, expected *Digests, workers int) (Verification, error) {
	return r.VerifyWithProgress(ctx, expected, workers, nil)
}

// VerifyWithProgress invokes progress in decoded byte order after each bounded
// batch. Returning an error stops verification, allowing controller safety checks.
func (r *Reader) VerifyWithProgress(ctx context.Context, expected *Digests, workers int, progress func(int64) error) (Verification, error) {
	if ctx == nil || workers < 1 || workers > 32 {
		return Verification{}, fmt.Errorf("context and 1..32 verification workers required")
	}
	if expected != nil && (len(expected.MD5) != 32 || len(expected.SHA1) != 40 || len(expected.SHA256) != 64) {
		return Verification{}, fmt.Errorf("all three expected source digests are required")
	}
	result := Verification{HasReadErrors: len(r.ranges) != 0}
	chunks := (uint64(r.size) + ChunkSize - 1) / ChunkSize
	type decoded struct {
		chunks [][]byte
		err    error
	}
	stop := make(chan struct{})
	batches := make(chan decoded, 1)
	go func() {
		defer close(batches)
		for at := uint64(0); at < chunks; at += uint64(verifyBatch) {
			select {
			case <-stop:
				return
			default:
			}
			b := decoded{chunks: make([][]byte, min(uint64(verifyBatch), chunks-at))}
			b.err = r.decodeChunks(at, b.chunks, workers)
			batches <- b
			if b.err != nil {
				return
			}
		}
	}()
	// The decoder finishes its current batch before Verify returns, so the caller can close the reader.
	defer func() {
		close(stop)
		for range batches {
		}
	}()
	digests := []hash.Hash{md5.New(), sha1.New(), sha256.New()}
	for b := range batches {
		if err := ctx.Err(); err != nil {
			return result, err
		}
		if b.err != nil {
			return result, b.err
		}
		var wg sync.WaitGroup
		for _, d := range digests {
			wg.Add(1)
			go func() {
				defer wg.Done()
				for _, c := range b.chunks {
					d.Write(c)
				}
			}()
		}
		wg.Wait()
		for _, c := range b.chunks {
			result.Bytes += int64(len(c))
		}
		if progress != nil {
			if err := progress(result.Bytes); err != nil {
				return result, err
			}
		}
	}
	if err := ctx.Err(); err != nil {
		return result, err
	}
	result.Digests = Digests{fmt.Sprintf("%x", digests[0].Sum(nil)), fmt.Sprintf("%x", digests[1].Sum(nil)), fmt.Sprintf("%x", digests[2].Sum(nil))}
	if result.Digests.MD5 != r.stored.MD5 || result.Digests.SHA1 != r.stored.SHA1 {
		return result, fmt.Errorf("%w: decoded image digests differ", ErrIntegrity)
	}
	if expected != nil && result.Digests != *expected {
		return result, fmt.Errorf("%w: image differs from acquisition digests", ErrIntegrity)
	}
	result.ContainerVerified = true
	result.SourceMatched = expected != nil && !result.HasReadErrors
	return result, nil
}

// decodeChunks decodes len(out) chunks from index first with workers goroutines,
// returning the error of the lowest failing chunk.
func (r *Reader) decodeChunks(first uint64, out [][]byte, workers int) error {
	errs := make([]error, len(out))
	var wg sync.WaitGroup
	for w := range min(workers, len(out)) {
		wg.Add(1)
		go func() {
			defer wg.Done()
			for i := w; i < len(out); i += workers {
				out[i], errs[i] = r.readChunk(first + uint64(i))
			}
		}()
	}
	wg.Wait()
	for _, err := range errs {
		if err != nil {
			return err
		}
	}
	return nil
}
