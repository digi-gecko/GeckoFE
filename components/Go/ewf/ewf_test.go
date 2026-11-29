package ewf

import (
	"bytes"
	"context"
	"crypto/md5"
	"crypto/sha1"
	"crypto/sha256"
	"errors"
	"fmt"
	"io"
	"math/rand"
	"os"
	"os/exec"
	"path/filepath"
	"reflect"
	"strings"
	"testing"
)

func randomBytes(size int) []byte {
	p := make([]byte, size)
	rand.New(rand.NewSource(42)).Read(p)
	return p
}

func sourceDigests(p []byte) Digests {
	return Digests{fmt.Sprintf("%x", md5.Sum(p)), fmt.Sprintf("%x", sha1.Sum(p)), fmt.Sprintf("%x", sha256.Sum256(p))}
}

func makeImage(t *testing.T, p []byte, opts Options) (*Writer, *Reader) {
	t.Helper()
	opts.BasePath = filepath.Join(t.TempDir(), "image")
	opts.Size = int64(len(p))
	w, err := NewWriter(context.Background(), opts)
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { w.Abort() })
	for at := 0; at < len(p); {
		end := min(at+777, len(p))
		n, err := w.Write(p[at:end])
		if err != nil || n != end-at {
			t.Fatalf("write n=%d err=%v", n, err)
		}
		at = end
	}
	if err := w.Close(); err != nil {
		t.Fatal(err)
	}
	r, err := Open(w.Paths()[0])
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { r.Close() })
	return w, r
}

func verifyWithLibewf(t *testing.T, path string, p []byte, expectErrors bool) {
	t.Helper()
	verifier := os.Getenv("EWF_VERIFIER")
	if verifier == "" {
		return
	}
	output, err := exec.Command(verifier, "-q", "-d", "sha256", path).CombinedOutput()
	if err != nil || !strings.Contains(string(output), "ewfverify: SUCCESS") {
		t.Fatalf("libewf rejected image (recovery=%t): %v\n%s", expectErrors, err, output)
	}
	d := sourceDigests(p)
	for _, digest := range []string{d.MD5, d.SHA1, d.SHA256} {
		if !strings.Contains(strings.ToLower(string(output)), digest) {
			t.Fatalf("source digest %s not found:\n%s", digest, output)
		}
	}
	if inspector := os.Getenv("EWF_INFO"); inspector != "" {
		output, err := exec.Command(inspector, path).CombinedOutput()
		if err != nil {
			t.Fatalf("libewf metadata inspection failed: %v\n%s", err, output)
		}
		if expectErrors && !strings.Contains(strings.ToLower(string(output)), "read errors during acquiry") {
			t.Fatalf("libewf did not expose recovery errors:\n%s", output)
		}
		t.Logf("libewf metadata:\n%s", output)
	}
}

func TestRoundTrip(t *testing.T) {
	for _, sector := range []uint32{512, 4096} {
		for _, mode := range []Compression{Balanced, Fast, Best, Uncompressed} {
			t.Run(fmt.Sprintf("sector_%d_compression_%d", sector, mode), func(t *testing.T) {
				p := randomBytes(6*ChunkSize + int(sector))
				// Cover both compressed and raw chunks in the same image.
				clear(p[ChunkSize : 2*ChunkSize])
				m := Metadata{"c": "CASE-1", "e": "Examiner", "t": "Notes <&> Unicode: \u03a9 \U0001f50d"}
				w, r := makeImage(t, p, Options{SectorSize: sector, Compression: mode, Metadata: m, SegmentSize: MinimumSegmentSize})
				if len(w.Paths()) < 2 {
					t.Fatal("segmentation was not exercised")
				}
				for _, path := range w.Paths() {
					info, err := os.Stat(path)
					if err != nil || info.Size() > MinimumSegmentSize {
						t.Fatalf("segment size exceeded: %v", err)
					}
				}
				got, err := io.ReadAll(r)
				if err != nil || !bytes.Equal(got, p) {
					t.Fatalf("roundtrip bytes=%d err=%v", len(got), err)
				}
				if r.Size() != int64(len(p)) || r.SectorSize() != sector {
					t.Fatal("geometry changed")
				}
				for k, value := range m {
					if r.Metadata()[k] != value {
						t.Fatalf("metadata %s changed: %q", k, r.Metadata()[k])
					}
				}
				for _, offset := range []int64{0, 1, int64(sector) - 1, ChunkSize - 1, int64(len(p)) - 1, int64(len(p)), int64(len(p)) + 1} {
					buf := make([]byte, 8192)
					n, err := r.ReadAt(buf, offset)
					want := min(len(buf), max(0, len(p)-int(offset)))
					if n != want || (want < len(buf) && !errors.Is(err, io.EOF)) || (want == len(buf) && err != nil) {
						t.Fatalf("ReadAt offset=%d n=%d want=%d err=%v", offset, n, want, err)
					}
					if want > 0 && !bytes.Equal(buf[:n], p[offset:int(offset)+want]) {
						t.Fatal("unaligned read differs")
					}
				}
				expected := sourceDigests(p)
				result, err := w.Result()
				if err != nil || result.Digests != expected {
					t.Fatalf("writer source hashes: %+v %v", result, err)
				}
				for _, workers := range []int{1, 4} {
					verified, err := r.Verify(context.Background(), &expected, workers)
					if err != nil || !verified.ContainerVerified || !verified.SourceMatched || verified.HasReadErrors || verified.Bytes != int64(len(p)) {
						t.Fatalf("verification %+v err=%v", verified, err)
					}
				}
				verifyWithLibewf(t, w.Paths()[0], p, false)
			})
		}
	}
}

func TestSmallMedia(t *testing.T) {
	for _, size := range []int{512, 4096, ChunkSize, ChunkSize + 512} {
		t.Run(fmt.Sprint(size), func(t *testing.T) {
			p := randomBytes(size)
			w, r := makeImage(t, p, Options{SingleFile: true})
			d := sourceDigests(p)
			if _, err := r.Verify(context.Background(), &d, 2); err != nil {
				t.Fatal(err)
			}
			verifyWithLibewf(t, w.Paths()[0], p, false)
		})
	}
}

func TestRecovery(t *testing.T) {
	base := filepath.Join(t.TempDir(), "recovery")
	w, err := NewWriter(context.Background(), Options{BasePath: base, Size: 4096, Recovery: true})
	if err != nil {
		t.Fatal(err)
	}
	defer w.Abort()
	first := randomBytes(512)
	if _, err := w.Write(first); err != nil {
		t.Fatal(err)
	}
	for _, count := range []uint64{1, 2} {
		if _, err := w.WriteRecoveredSectors(count); err != nil {
			t.Fatal(err)
		}
	}
	last := randomBytes(2048)
	if _, err := w.Write(last); err != nil {
		t.Fatal(err)
	}
	if err := w.Close(); err != nil {
		t.Fatal(err)
	}
	r, err := Open(w.Paths()[0])
	if err != nil {
		t.Fatal(err)
	}
	defer r.Close()
	if !reflect.DeepEqual(r.RecoveryRanges(), []SectorRange{{1, 3}}) {
		t.Fatalf("recovery ranges %+v", r.RecoveryRanges())
	}
	p := append(append(append([]byte(nil), first...), make([]byte, 1536)...), last...)
	d := sourceDigests(p)
	v, err := r.Verify(context.Background(), &d, 2)
	if err != nil || !v.ContainerVerified || !v.HasReadErrors || v.SourceMatched {
		t.Fatalf("recovery must not claim exact source match: %+v %v", v, err)
	}
	verifyWithLibewf(t, w.Paths()[0], p, true)
}

func TestLifecycleAndCancellation(t *testing.T) {
	newWriter := func(ctx context.Context) *Writer {
		t.Helper()
		w, err := NewWriter(ctx, Options{BasePath: filepath.Join(t.TempDir(), "image"), Size: 512})
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(func() { w.Abort() })
		return w
	}
	t.Run("close_twice", func(t *testing.T) {
		w := newWriter(context.Background())
		w.Write(make([]byte, 512))
		if err := w.Close(); err != nil {
			t.Fatal(err)
		}
		before, _ := os.ReadFile(w.Paths()[0])
		if err := w.Close(); err != nil {
			t.Fatal(err)
		}
		if _, err := w.Write([]byte{1}); !errors.Is(err, ErrClosed) {
			t.Fatal(err)
		}
		after, _ := os.ReadFile(w.Paths()[0])
		if !bytes.Equal(before, after) {
			t.Fatal("second close changed image")
		}
	})
	t.Run("incomplete_sticky", func(t *testing.T) {
		w := newWriter(context.Background())
		if err := w.Close(); err == nil {
			t.Fatal("incomplete close succeeded")
		}
		if _, err := w.Result(); err == nil {
			t.Fatal("incomplete image has a result")
		}
		if _, err := Open(w.Paths()[0]); err == nil {
			t.Fatal("partial image accepted")
		}
	})
	t.Run("cancel", func(t *testing.T) {
		ctx, cancel := context.WithCancel(context.Background())
		w := newWriter(ctx)
		cancel()
		if _, err := w.Write(make([]byte, 512)); !errors.Is(err, context.Canceled) {
			t.Fatal(err)
		}
		if err := w.Close(); !errors.Is(err, context.Canceled) {
			t.Fatal(err)
		}
		if _, err := Open(w.Paths()[0]); err == nil {
			t.Fatal("cancelled image accepted")
		}
	})
	t.Run("abort", func(t *testing.T) {
		w := newWriter(context.Background())
		w.Write(make([]byte, 512))
		if !errors.Is(w.Abort(), ErrAborted) {
			t.Fatal("abort did not report incomplete state")
		}
		if _, err := Open(w.Paths()[0]); err == nil {
			t.Fatal("aborted image accepted")
		}
	})
	t.Run("strict_recovery_rejected", func(t *testing.T) {
		w := newWriter(context.Background())
		if _, err := w.WriteRecoveredSectors(1); err == nil {
			t.Fatal("strict writer accepted recovery")
		}
		if err := w.Close(); err == nil {
			t.Fatal("failed writer finalized")
		}
	})
}

type faultFile struct {
	*os.File
	budget   int
	short    bool
	syncErr  error
	closeErr error
}

var errInjected = errors.New("injected storage failure")

func (f *faultFile) Write(p []byte) (int, error) {
	if len(p) > f.budget {
		n := max(0, f.budget)
		f.budget = 0
		if n > 0 {
			if _, err := f.File.Write(p[:n]); err != nil {
				return 0, err
			}
		}
		if f.short {
			return n, nil
		}
		return n, errInjected
	}
	f.budget -= len(p)
	return f.File.Write(p)
}
func (f *faultFile) Sync() error  { return f.syncErr }
func (f *faultFile) Close() error { return errors.Join(f.File.Close(), f.closeErr) }

func TestStorageFailures(t *testing.T) {
	for _, tc := range []struct {
		name              string
		budget            int
		short             bool
		syncErr, closeErr error
	}{
		{"header_short_write", 5, true, nil, nil},
		{"payload_short_write", 1800, true, nil, nil},
		{"disk_full", 1800, false, nil, nil},
		{"sync_failure", 100000, false, errInjected, nil},
		{"close_failure", 100000, false, nil, errInjected},
	} {
		t.Run(tc.name, func(t *testing.T) {
			opts := Options{BasePath: filepath.Join(t.TempDir(), "fault"), Size: ChunkSize, Create: func(path string) (SegmentFile, error) {
				f, err := os.OpenFile(path, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
				if err != nil {
					return nil, err
				}
				return &faultFile{f, tc.budget, tc.short, tc.syncErr, tc.closeErr}, nil
			}}
			w, err := NewWriter(context.Background(), opts)
			if err == nil {
				_, writeErr := w.Write(randomBytes(ChunkSize))
				closeErr := w.Close()
				if writeErr == nil && closeErr == nil {
					t.Fatal("storage failure reported success")
				}
				if _, err := w.Result(); err == nil {
					t.Fatal("failed image has successful result")
				}
			}
		})
	}
}

func TestCorruptionAndMissingSegments(t *testing.T) {
	for _, kind := range []string{"descriptor", "table", "table_mirror", "chunk", "truncated", "missing_segment"} {
		t.Run(kind, func(t *testing.T) {
			p := randomBytes(6*ChunkSize + 512)
			w, r := makeImage(t, p, Options{SegmentSize: MinimumSegmentSize, Compression: Uncompressed})
			path := w.Paths()[0]
			// The reader holds its segments open; release them before tampering.
			r.Close()
			switch kind {
			case "missing_segment":
				if err := os.Remove(w.Paths()[1]); err != nil {
					t.Fatal(err)
				}
			default:
				data, err := os.ReadFile(path)
				if err != nil {
					t.Fatal(err)
				}
				offset := 20
				switch kind {
				case "table":
					offset = int(r.groups[0].table) + 24
				case "table_mirror":
					offset = int(r.groups[0].table) + 24 + 4*int(r.groups[0].count) + 4 + descriptorSize + 24
				case "chunk":
					offset = int(r.groups[0].dataStart)
				case "truncated":
					data = data[:len(data)-1]
				}
				if kind != "truncated" {
					data[offset] ^= 0x40
				}
				if err := os.WriteFile(path, data, 0600); err != nil {
					t.Fatal(err)
				}
			}
			damaged, err := Open(path)
			if err == nil {
				defer damaged.Close()
				if _, err := damaged.Verify(context.Background(), nil, 2); err == nil {
					t.Fatal("damaged/incomplete image verified")
				}
			}
		})
	}
}

func TestSegmentNames(t *testing.T) {
	for number, suffix := range map[int]string{1: "E01", 99: "E99", 100: "EAA", 775: "EZZ", 776: "FAA", 14971: "ZZZ"} {
		got, err := SegmentName("image", number)
		if err != nil || got != "image."+suffix {
			t.Fatalf("%d: %s %v", number, got, err)
		}
	}
}

func TestNoOverwrite(t *testing.T) {
	base := filepath.Join(t.TempDir(), "image")
	path := base + ".E01"
	if err := os.WriteFile(path, []byte("evidence"), 0600); err != nil {
		t.Fatal(err)
	}
	if _, err := NewWriter(context.Background(), Options{BasePath: base, Size: 512}); err == nil {
		t.Fatal("existing image overwritten")
	}
	got, _ := os.ReadFile(path)
	if string(got) != "evidence" {
		t.Fatal("existing evidence changed")
	}
}

func TestDefaultsAndInvalidOptions(t *testing.T) {
	opts := Options{BasePath: filepath.Join(t.TempDir(), "defaults"), Size: 512}
	w, err := NewWriter(context.Background(), opts)
	if err != nil {
		t.Fatal(err)
	}
	if w.opts.SegmentSize != 8<<30 || w.opts.Recovery {
		t.Fatal("incorrect defaults")
	}
	w.Abort()
	for _, change := range []func(*Options){
		func(o *Options) { o.Size = 0 },
		func(o *Options) { o.Size = 513 },
		func(o *Options) { o.SectorSize = 1024 },
		func(o *Options) { o.Compression = 200 },
		func(o *Options) { o.SegmentSize = -1 },
		func(o *Options) { o.Metadata = Metadata{"invalid": "value"} },
		func(o *Options) { o.Metadata = Metadata{"c": "\x00"} },
		func(o *Options) { o.Metadata = Metadata{"c": string([]byte{0xff})} },
		func(o *Options) { o.BasePath += ".E01" },
	} {
		copy := opts
		change(&copy)
		if bad, err := NewWriter(context.Background(), copy); err == nil {
			bad.Abort()
			t.Fatal("invalid options accepted")
		}
	}
}

func TestVerificationFailureAndCancellation(t *testing.T) {
	p := randomBytes(ChunkSize + 512)
	_, r := makeImage(t, p, Options{})
	expected := sourceDigests(p)
	expected.SHA256 = strings.Repeat("0", 64)
	if v, err := r.Verify(context.Background(), &expected, 2); err == nil || v.ContainerVerified || v.SourceMatched {
		t.Fatal("wrong source digest accepted")
	}
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	if v, err := r.Verify(ctx, nil, 2); !errors.Is(err, context.Canceled) || v.ContainerVerified {
		t.Fatal("cancelled verification succeeded")
	}
	if v, err := r.Verify(context.Background(), nil, 2); err != nil || !v.ContainerVerified || v.SourceMatched {
		t.Fatal("internal verification incorrectly claimed source provenance")
	}
	r.Close()
	if _, err := r.ReadAt(make([]byte, 1), 0); !errors.Is(err, ErrClosed) {
		t.Fatal("read after close accepted")
	}
}

func TestGroupAndSegmentBounds(t *testing.T) {
	// Small groups, so several fit in a test image; the default is a full table.
	defer func(previous int) { groupChunks = previous }(groupChunks)
	groupChunks = 64
	p := randomBytes((groupChunks+2)*ChunkSize + 512)
	w, r := makeImage(t, p, Options{SingleFile: true, Compression: Uncompressed})
	if len(w.Paths()) != 1 || len(r.groups) != 2 {
		t.Fatalf("files=%d groups=%d", len(w.Paths()), len(r.groups))
	}
	// Chunks are streamed to the file: the writer holds one chunk, the table entries and
	// its write buffer, however large the group.
	if w.out.Size() != segmentBuffer || cap(w.chunk) > ChunkSize || cap(w.entries) > groupChunks {
		t.Fatalf("writer buffer limits exceeded: %d %d %d", w.out.Size(), cap(w.chunk), cap(w.entries))
	}
	d := sourceDigests(p)
	if _, err := r.Verify(context.Background(), &d, 4); err != nil {
		t.Fatal(err)
	}
	verifyWithLibewf(t, w.Paths()[0], p, false)
}

// TestFullTables checks the default layout: groups of a full 16375-entry table, as EnCase
// and libewf write. X-Ways reported a 512 GB image made of 64-chunk groups as incomplete.
func TestFullTables(t *testing.T) {
	chunks := maxTableEntries + 3
	size := int64(chunks)*ChunkSize - 512 // a short last chunk too
	base := filepath.Join(t.TempDir(), "full")
	w, err := NewWriter(context.Background(), Options{BasePath: base, Size: size, Compression: Fast})
	if err != nil {
		t.Fatal(err)
	}
	defer w.Abort()
	block := make([]byte, ChunkSize)
	all := sha256.New()
	for left := size; left > 0; {
		n := min(int64(len(block)), left)
		// Varied but compressible: each chunk differs, so an offset mistake changes the hash.
		for i := range block[:n] {
			block[i] = byte((size - left + int64(i)) / 4096)
		}
		if _, err := w.Write(block[:n]); err != nil {
			t.Fatal(err)
		}
		all.Write(block[:n])
		left -= n
	}
	if err := w.Close(); err != nil {
		t.Fatal(err)
	}
	r, err := Open(w.Paths()[0])
	if err != nil {
		t.Fatal(err)
	}
	defer r.Close()
	if len(r.groups) != 2 || r.groups[0].count != maxTableEntries || r.groups[1].count != 3 {
		t.Fatalf("groups=%d, want 2 of %d and 3 chunks", len(r.groups), maxTableEntries)
	}
	digests, err := r.Verify(context.Background(), nil, 4)
	if err != nil {
		t.Fatal(err)
	}
	if want := fmt.Sprintf("%x", all.Sum(nil)); !strings.EqualFold(digests.Digests.SHA256, want) {
		t.Fatalf("SHA-256 %s, want %s", digests.Digests.SHA256, want)
	}
}

func TestSegmentAlphabeticTransition(t *testing.T) {
	if testing.Short() {
		t.Skip("100-segment interoperability test")
	}
	p := randomBytes(200*ChunkSize + 512)
	w, r := makeImage(t, p, Options{SegmentSize: MinimumSegmentSize, Compression: Uncompressed})
	if len(w.Paths()) < 100 {
		t.Fatal("alphabetic segment naming was not reached")
	}
	d := sourceDigests(p)
	if _, err := r.Verify(context.Background(), &d, 4); err != nil {
		t.Fatal(err)
	}
	verifyWithLibewf(t, w.Paths()[0], p, false)
}
