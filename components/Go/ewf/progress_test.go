package ewf

import (
	"context"
	"errors"
	"testing"
)

func TestVerifyWithProgress(t *testing.T) {
	defer func(n int) { verifyBatch = n }(verifyBatch)
	verifyBatch = 2 // several batches, so the decode and hash stages overlap
	p := randomBytes(ChunkSize*5 + 512)
	_, r := makeImage(t, p, Options{})
	expected := sourceDigests(p)
	var previous int64
	v, err := r.VerifyWithProgress(context.Background(), &expected, 2, func(n int64) error {
		if n <= previous || n > int64(len(p)) || n-previous > int64(verifyBatch)*ChunkSize {
			t.Fatal(n, previous)
		}
		previous = n
		return nil
	})
	if err != nil || !v.ContainerVerified || !v.SourceMatched || previous != int64(len(p)) {
		t.Fatal(v, err, previous)
	}
	reject := errors.New("controller stopped")
	v, err = r.VerifyWithProgress(context.Background(), &expected, 2, func(int64) error { return reject })
	if !errors.Is(err, reject) || v.ContainerVerified || v.SourceMatched {
		t.Fatal(v, err)
	}
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()
	v, err = r.VerifyWithProgress(ctx, &expected, 2, func(int64) error { cancel(); return nil })
	if !errors.Is(err, context.Canceled) || v.ContainerVerified || v.SourceMatched {
		t.Fatal(v, err)
	}
}
