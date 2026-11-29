package ewf

import (
	"context"
	"testing"
)

// storedLastChunk returns the decoded length of the image's final chunk as stored, before
// the reader trims it to the media size.
func storedLastChunk(t *testing.T, r *Reader) int {
	t.Helper()
	g := r.groups[len(r.groups)-1]
	local := g.count - 1
	entries := make([]byte, 4)
	if _, err := r.files[g.file].ReadAt(entries, g.table+tableHeaderSize+int64(local)*4); err != nil {
		t.Fatal(err)
	}
	window := g
	window.count = 1
	start, end, err := window.bounds(entries, 0)
	if err != nil {
		t.Fatal(err)
	}
	p := make([]byte, end-start)
	if _, err := r.files[g.file].ReadAt(p, int64(start)); err != nil {
		t.Fatal(err)
	}
	if le.Uint32(entries)>>31 == 1 {
		if p, err = decompress(p, ChunkSize); err != nil {
			t.Fatal(err)
		}
		return len(p)
	}
	return len(p) - 4 // the Adler-32
}

// FTK Imager reports a zero-padded final chunk as bad blocks, so a partial final chunk must
// be stored at its real length, compressed or not.
func TestPartialLastChunkNotPadded(t *testing.T) {
	const tail = 48 * 512 // the 48-sector final chunk FTK flagged on a 256 GB stick
	for _, tc := range []struct {
		name string
		data []byte
		opts Options
	}{
		{"compressed", append(make([]byte, 2*ChunkSize), make([]byte, tail)...), Options{}},
		{"stored", randomBytes(2*ChunkSize + tail), Options{Compression: Uncompressed}},
		{"incompressible", randomBytes(2*ChunkSize + tail), Options{}},
	} {
		t.Run(tc.name, func(t *testing.T) {
			_, r := makeImage(t, tc.data, tc.opts)
			if n := storedLastChunk(t, r); n != tail {
				t.Fatalf("final chunk stored as %d bytes, want %d", n, tail)
			}
			expected := sourceDigests(tc.data)
			if v, err := r.Verify(context.Background(), &expected, 2); err != nil || !v.SourceMatched {
				t.Fatal(v, err)
			}
		})
	}
}
