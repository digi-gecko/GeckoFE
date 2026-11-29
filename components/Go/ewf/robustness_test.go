package ewf

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"hash/adler32"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"sync"
	"testing"
)

func TestMalformedStructures(t *testing.T) {
	for _, kind := range []string{"size_underflow", "offset_cycle", "table_count", "table_bounds", "volume_geometry", "metadata_short", "decompression_limit"} {
		t.Run(kind, func(t *testing.T) {
			w, r := makeImage(t, randomBytes(ChunkSize+512), Options{Compression: Uncompressed})
			path := w.Paths()[0]
			p, err := os.ReadFile(path)
			if err != nil {
				t.Fatal(err)
			}
			switch kind {
			case "size_underflow":
				le.PutUint64(p[13+24:], 1)
				seal(p[13 : 13+descriptorSize])
			case "offset_cycle":
				le.PutUint64(p[13+16:], 13)
				seal(p[13 : 13+descriptorSize])
			case "table_count", "table_bounds":
				at := int(r.groups[0].table)
				if kind == "table_count" {
					le.PutUint32(p[at:], ^uint32(0))
				} else {
					le.PutUint64(p[at+8:], ^uint64(0))
				}
				seal(p[at : at+24])
			case "volume_geometry":
				for at := 13; at+descriptorSize < len(p); {
					if string(bytes.TrimRight(p[at:at+16], "\x00")) == "volume" {
						payloadAt := at + descriptorSize
						le.PutUint32(p[payloadAt+12:], 0)
						seal(p[payloadAt : payloadAt+1052])
						break
					}
					at = int(le.Uint64(p[at+16:]))
				}
			case "metadata_short":
				if _, err := parseHeader([]byte{0xff}); err == nil {
					t.Fatal("short metadata accepted")
				}
				return
			case "decompression_limit":
				packed, err := compress(make([]byte, 1024), 1)
				if err != nil {
					t.Fatal(err)
				}
				if _, err := decompress(packed, 10); err == nil {
					t.Fatal("oversized decompression accepted")
				}
				return
			}
			if err := os.WriteFile(path, p, 0600); err != nil {
				t.Fatal(err)
			}
			if bad, err := Open(path); err == nil {
				bad.Close()
				t.Fatal("invalid structure accepted")
			}
		})
	}
}

func TestMetadataProfiles(t *testing.T) {
	p := make([]byte, 512)
	m := Metadata{"c": "CASE-123", "e": "Examiner \u03a9", "t": "Plain notes"}
	w, r := makeImage(t, p, Options{Metadata: m})
	for k, value := range m {
		if r.Metadata()[k] != value {
			t.Fatalf("standard E01 field %s differs", k)
		}
	}
	if inspector := os.Getenv("EWF_INFO"); inspector != "" {
		out, err := exec.Command(inspector, w.Paths()[0]).CombinedOutput()
		if err != nil || strings.Contains(string(out), "EWFX") || !strings.Contains(string(out), "CASE-123") {
			t.Fatalf("standard E01 profile not recognised: %v\n%s", err, out)
		}
	}
	for _, value := range []string{"one\ntwo", "tab\there", "carriage\rreturn"} {
		opts := Options{BasePath: filepath.Join(t.TempDir(), "invalid"), Size: 512, Metadata: Metadata{"t": value}}
		if w, err := NewWriter(context.Background(), opts); err == nil {
			w.Abort()
			t.Fatalf("E01 header accepted control characters in %q", value)
		}
	}
}

type countingFile struct {
	*os.File
	reads *int
}

func (f countingFile) ReadAt(p []byte, off int64) (int, error) {
	*f.reads++
	return f.File.ReadAt(p, off)
}

func TestCustomSegmentOpener(t *testing.T) {
	p := randomBytes(4*ChunkSize + 512)
	w, _ := makeImage(t, p, Options{SegmentSize: MinimumSegmentSize})
	opened, reads := 0, 0
	r, err := OpenContext(context.Background(), w.Paths()[0], ReadOptions{Open: func(path string) (SegmentReader, error) {
		opened++
		f, err := os.Open(path)
		return countingFile{f, &reads}, err
	}})
	if err != nil {
		t.Fatal(err)
	}
	d := sourceDigests(p)
	if _, err := r.Verify(context.Background(), &d, 2); err != nil {
		t.Fatal(err)
	}
	if err := r.Close(); err != nil {
		t.Fatal(err)
	}
	if opened != len(w.Paths()) || reads == 0 {
		t.Fatalf("each segment must be opened once through the supplied opener: opened=%d segments=%d reads=%d", opened, len(w.Paths()), reads)
	}
}

func TestConcurrentReads(t *testing.T) {
	p := randomBytes(5*ChunkSize + 512)
	_, r := makeImage(t, p, Options{})
	var wg sync.WaitGroup
	for g := 0; g < 8; g++ {
		wg.Add(1)
		go func(g int) {
			defer wg.Done()
			for i := 0; i < 10; i++ {
				offset := (g*777 + i*4096) % (len(p) - 8192)
				buf := make([]byte, 8192)
				n, err := r.ReadAt(buf, int64(offset))
				if n != len(buf) || err != nil || !bytes.Equal(buf, p[offset:offset+len(buf)]) {
					t.Errorf("concurrent ReadAt bytes=%d err=%v", n, err)
					return
				}
			}
		}(g)
	}
	wg.Wait()
}

func TestSeekAndRead(t *testing.T) {
	p := randomBytes(ChunkSize + 512)
	_, r := makeImage(t, p, Options{})
	if n, err := r.Seek(-512, io.SeekEnd); err != nil || n != int64(len(p)-512) {
		t.Fatalf("SeekEnd position=%d err=%v", n, err)
	}
	tail, err := io.ReadAll(r)
	if err != nil || !bytes.Equal(tail, p[len(p)-512:]) {
		t.Fatalf("tail read: %v", err)
	}
	if _, err := r.Seek(1, io.SeekStart); err != nil {
		t.Fatal(err)
	}
	if n, err := r.Seek(511, io.SeekCurrent); err != nil || n != 512 {
		t.Fatalf("SeekCurrent position=%d err=%v", n, err)
	}
	for _, tc := range []struct {
		offset int64
		whence int
	}{{-1, io.SeekStart}, {0, 99}, {1<<63 - 1, io.SeekCurrent}} {
		if _, err := r.Seek(tc.offset, tc.whence); err == nil {
			t.Fatal("invalid seek accepted")
		}
	}
	if _, err := r.ReadAt(make([]byte, 1), -1); err == nil {
		t.Fatal("negative read accepted")
	}
	if n, err := r.ReadAt(nil, r.Size()); n != 0 || err != nil {
		t.Fatalf("empty read n=%d err=%v", n, err)
	}
	r.Close()
	if _, err := r.Seek(0, io.SeekStart); !errors.Is(err, ErrClosed) {
		t.Fatal("seek after close accepted")
	}
}

func TestMaximumRecoveryRanges(t *testing.T) {
	size := int64(MaxRecoveryRanges*2) * 512
	w, err := NewWriter(context.Background(), Options{
		BasePath: filepath.Join(t.TempDir(), "errors"), Size: size,
		Recovery: true, SegmentSize: MinimumSegmentSize,
	})
	if err != nil {
		t.Fatal(err)
	}
	defer w.Abort()
	zero := make([]byte, 512)
	for i := 0; i < MaxRecoveryRanges; i++ {
		if _, err := w.WriteRecoveredSectors(1); err != nil {
			t.Fatal(err)
		}
		if _, err := w.Write(zero); err != nil {
			t.Fatal(err)
		}
	}
	if err := w.Close(); err != nil {
		t.Fatal(err)
	}
	r, err := Open(w.Paths()[0])
	if err != nil {
		t.Fatal(err)
	}
	defer r.Close()
	if len(r.RecoveryRanges()) != MaxRecoveryRanges {
		t.Fatal("error ranges were dropped")
	}
	for _, path := range w.Paths() {
		info, err := os.Stat(path)
		if err != nil || info.Size() > MinimumSegmentSize {
			t.Fatalf("recovery section exceeded segment size: %v", err)
		}
	}
	verifyWithLibewf(t, w.Paths()[0], make([]byte, size), true)
}

func TestExistingContinuationIsNotOverwritten(t *testing.T) {
	base := filepath.Join(t.TempDir(), "image")
	existing := base + ".E02"
	if err := os.WriteFile(existing, []byte("original"), 0600); err != nil {
		t.Fatal(err)
	}
	w, err := NewWriter(context.Background(), Options{BasePath: base, Size: 4 * ChunkSize, SegmentSize: MinimumSegmentSize, Compression: Uncompressed})
	if err != nil {
		t.Fatal(err)
	}
	_, writeErr := w.Write(randomBytes(4 * ChunkSize))
	closeErr := w.Close()
	if writeErr == nil && closeErr == nil {
		t.Fatal("continuation collision reported success")
	}
	got, _ := os.ReadFile(existing)
	if string(got) != "original" {
		t.Fatal("existing continuation changed")
	}
}

func TestStickyWriteAndCloseErrors(t *testing.T) {
	base := filepath.Join(t.TempDir(), "failure")
	w, err := NewWriter(context.Background(), Options{
		BasePath: base, Size: 512,
		Create: func(path string) (SegmentFile, error) {
			f, err := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
			if err != nil {
				return nil, err
			}
			return &faultFile{File: f, budget: 100000, closeErr: errInjected}, nil
		},
	})
	if err != nil {
		t.Fatal(err)
	}
	if _, err := w.Write(make([]byte, 513)); err == nil {
		t.Fatal("excess source data accepted")
	}
	if err := w.Close(); !errors.Is(err, errInjected) {
		t.Fatalf("close error was swallowed after earlier failure: %v", err)
	}
	if _, err := w.Write(nil); err == nil {
		t.Fatal("sticky failure was cleared")
	}
}

func TestRecoveryBounds(t *testing.T) {
	for _, kind := range []string{"unaligned", "past_end", "too_many_ranges"} {
		t.Run(kind, func(t *testing.T) {
			w, err := NewWriter(context.Background(), Options{
				BasePath: filepath.Join(t.TempDir(), "recovery"), Size: 4096, Recovery: true,
			})
			if err != nil {
				t.Fatal(err)
			}
			defer w.Abort()
			count := uint64(1)
			switch kind {
			case "unaligned":
				w.Write([]byte{1})
			case "past_end":
				count = 9
			case "too_many_ranges":
				w.ranges = make([]SectorRange, MaxRecoveryRanges)
				w.ranges[len(w.ranges)-1] = SectorRange{100, 1}
			}
			if _, err := w.WriteRecoveredSectors(count); err == nil {
				t.Fatal("invalid recovery range accepted")
			}
		})
	}
}

func FuzzParseHeader(f *testing.F) {
	f.Add([]byte("1\nmain\nc\ntest\n"))
	f.Add([]byte{0xff, 0xfe})
	f.Add([]byte{})
	f.Fuzz(func(t *testing.T, p []byte) {
		if len(p) > maxMetadata {
			t.Skip()
		}
		parseHeader(p)
	})
}

func FuzzOpen(f *testing.F) {
	w, err := NewWriter(context.Background(), Options{BasePath: filepath.Join(f.TempDir(), "seed"), Size: 512})
	if err != nil {
		f.Fatal(err)
	}
	if _, err := w.Write(make([]byte, 512)); err != nil {
		f.Fatal(err)
	}
	if err := w.Close(); err != nil {
		f.Fatal(err)
	}
	seed, err := os.ReadFile(w.Paths()[0])
	if err != nil {
		f.Fatal(err)
	}
	f.Add(seed)
	f.Add([]byte("EVF"))
	f.Fuzz(func(t *testing.T, p []byte) {
		if len(p) > 1<<20 {
			t.Skip()
		}
		path := filepath.Join(t.TempDir(), "fuzz.E01")
		if err := os.WriteFile(path, p, 0600); err != nil {
			t.Fatal(err)
		}
		r, err := Open(path)
		if err == nil {
			defer r.Close()
			var chunk [ChunkSize]byte
			r.ReadAt(chunk[:], 0)
		}
	})
}

func BenchmarkWrite(b *testing.B) {
	for _, mode := range []Compression{Fast, Balanced, Best, Uncompressed} {
		b.Run(fmt.Sprint(mode), func(b *testing.B) {
			p := randomBytes(4 << 20)
			clear(p[:len(p)/2])
			dir := b.TempDir()
			b.SetBytes(int64(len(p)))
			b.ReportAllocs()
			b.ResetTimer()
			for i := 0; i < b.N; i++ {
				base := filepath.Join(dir, fmt.Sprintf("image-%d", i))
				w, err := NewWriter(context.Background(), Options{BasePath: base, Size: int64(len(p)), SingleFile: true, Compression: mode})
				if err != nil {
					b.Fatal(err)
				}
				if _, err := w.Write(p); err != nil {
					w.Abort()
					b.Fatal(err)
				}
				if err := w.Close(); err != nil {
					b.Fatal(err)
				}
				b.StopTimer()
				if err := os.Remove(w.Paths()[0]); err != nil {
					b.Fatal(err)
				}
				b.StartTimer()
			}
		})
	}
}

func TestCorruptRawChecksum(t *testing.T) {
	data := make([]byte, 12)
	le.PutUint32(data[8:], adler32.Checksum(data[:8]))
	if err := check(data); err != nil {
		t.Fatal(err)
	}
	data[0] = 1
	if !errors.Is(check(data), ErrIntegrity) {
		t.Fatal("raw checksum mismatch ignored")
	}
	if err := writeAll(shortWriter{}, []byte{1}); !errors.Is(err, io.ErrShortWrite) {
		t.Fatal("short write accepted")
	}
}

type shortWriter struct{}

func (shortWriter) Write([]byte) (int, error) { return 0, nil }
