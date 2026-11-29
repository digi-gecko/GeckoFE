package imager

import (
	"bytes"
	"context"
	"errors"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"syscall"
	"testing"
)

func TestNativeMediaClassifier(t *testing.T) {
	for _, code := range []syscall.Errno{23, 27, 30} {
		if !IsMediaReadError(errors.Join(errors.New("read failed"), code)) {
			t.Fatal(code)
		}
	}
	// 1117 (ERROR_IO_DEVICE) is how USB bridges report resets and removal.
	for _, code := range []syscall.Errno{5, 6, 19, 21, 38, 1117, 1167} {
		if IsMediaReadError(code) {
			t.Fatal("non-media error permits substitution", code)
		}
	}
}

// A disk that went away is told apart from a damaged one, for a plain message.
func TestSourceGone(t *testing.T) {
	for _, code := range []syscall.Errno{20, 55, 433, 1167} {
		if !IsSourceGone(&os.PathError{Op: "read", Path: "\\\\.\\PhysicalDrive1", Err: code}) {
			t.Fatal(code)
		}
	}
	for _, code := range []syscall.Errno{23, 27, 30, 5, 1117} {
		if IsSourceGone(code) {
			t.Fatal("not a disconnection", code)
		}
	}
}

// goneDuringRetry fails the bulk read with a damaged sector, then disappears while
// the sectors are re-read one at a time (the Retry policy).
type goneDuringRetry struct{ data []byte }

func (s goneDuringRetry) ReadAt(p []byte, off int64) (int, error) {
	if len(p) > 512 {
		return 0, errorCRC
	}
	if off >= 1024 {
		return 0, &os.PathError{Op: "read", Path: `\\.\PhysicalDrive1`, Err: syscall.Errno(433)}
	}
	return copy(p, s.data[off:]), nil
}

// A disk pulled during the Retry policy's sector re-reads gets the same plain message as one pulled mid-read.
func TestSourceGoneDuringRetry(t *testing.T) {
	p := sample(8192)
	q := request(t, "RAW", len(p))
	q.ReadPolicy = "recovery"
	r, e := Run(context.Background(), q, goneDuringRetry{p}, allow, noProgress, IsMediaReadError)
	if e == nil || !strings.Contains(e.Error(), "the source disk disconnected during the acquisition, at byte 1024") || r.ReadErrorAt == nil || *r.ReadErrorAt != 1024 {
		t.Fatal(r, e)
	}
}

// The path must match what Disk Imager sends, or every physical acquisition is refused.
func TestPhysicalDrivePath(t *testing.T) {
	if got := physicalDrivePath(3); got != "\\\\.\\PhysicalDrive3" {
		t.Fatalf("physicalDrivePath(3) = %q", got)
	}
	_, _, err := OpenPhysical(Request{SourcePath: "\\\\.\\PhysicalDrive1", Source: Device{Number: 1}, Destination: Device{Number: 1}, BootDisk: 0})
	if err == nil || !strings.Contains(err.Error(), "roles") {
		t.Fatalf("source equal to destination accepted: %v", err)
	}
}

func TestUncachedReadAt(t *testing.T) {
	// More windows than are cached, so reads cross windows and evict them.
	data := sample((windowCount+2)*windowSize + 512)
	path := filepath.Join(t.TempDir(), "image.raw")
	if err := os.WriteFile(path, data, 0600); err != nil {
		t.Fatal(err)
	}
	f, err := openUncached(path)
	if err != nil {
		t.Fatal(err)
	}
	defer f.Close()
	align := f.alignment()
	if align < 4096 || align&(align-1) != 0 {
		t.Fatal("alignment", align)
	}
	for _, tc := range []struct{ off, length int }{
		{0, 4096}, {0, len(data)}, {1, 100}, {4095, 2}, {4096, 8192}, {len(data) - 1, 1},
		{len(data) - 512, 4096}, {len(data), 10}, {len(data) + 4096, 10},
		{windowSize - 3, 10}, {5*windowSize + 7, 100}, {8, 8}, {2*windowSize - 1, windowSize + 2}, {3 * windowSize, 4},
	} {
		p := make([]byte, tc.length)
		n, err := f.ReadAt(p, int64(tc.off))
		want := min(tc.length, max(0, len(data)-tc.off))
		if n != want || (want < tc.length && !errors.Is(err, io.EOF)) || (want == tc.length && err != nil) {
			t.Fatalf("ReadAt(%d, %d) n=%d want=%d err=%v", tc.off, tc.length, n, want, err)
		}
		if n > 0 && !bytes.Equal(p[:n], data[tc.off:tc.off+n]) {
			t.Fatalf("ReadAt(%d, %d) returned different bytes", tc.off, tc.length)
		}
	}
	// The aligned fast path reads straight into a caller buffer.
	p := alignedBuffer(windowSize, align)
	if n, err := f.ReadAt(p, 0); n != len(p) || err != nil || !bytes.Equal(p, data[:len(p)]) {
		t.Fatal(n, err)
	}
	d, err := verifyRaw(context.Background(), path, int64(len(data)), func(int64) error { return nil })
	if err != nil || d != digest(data) {
		t.Fatal(d, err)
	}
}

func TestOutputJunctionRejected(t *testing.T) {
	parent := t.TempDir()
	target := t.TempDir()
	link := filepath.Join(parent, "junction")
	out, err := exec.Command("cmd.exe", "/c", "mklink", "/J", link, target).CombinedOutput()
	if err != nil {
		t.Fatalf("create test junction: %v: %s", err, out)
	}
	defer func() {
		if err := os.Remove(link); err != nil {
			t.Error(err)
		}
	}()
	if err := rejectReparse(link); err == nil {
		t.Fatal("junction not rejected")
	}
	if err := noLinks(link); err == nil {
		t.Fatal("junction ancestor not rejected")
	}
	if err := rejectReparse(parent); err != nil {
		t.Fatal(err)
	}
}
