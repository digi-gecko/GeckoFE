package imager

import (
	"bytes"
	"context"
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

	"geckofe/ewf"
)

var mediaError = errors.New("synthetic media CRC failure")

func noGuard(context.Context) error { return nil }

var allow = Guards{Check: noGuard, Final: noGuard}

func noProgress(string, int64, int64) error { return nil }
func isMedia(err error) bool                { return errors.Is(err, mediaError) }
func request(t *testing.T, format string, size int) Request {
	t.Helper()
	return Request{Protocol: 1, SourceMode: "file-test", Source: Device{Size: int64(size), SectorSize: 512},
		OutputRoot: t.TempDir(), ImageName: "Evidence-01", Format: format, SessionID: "session-test",
		CaseNumber: "CASE-42", EvidenceNumber: "ITEM-1", UniqueDescription: "USB evidence",
		Examiner: "Test examiner", Notes: "Synthetic validation - not case evidence"}
}
func sample(n int) []byte         { p := make([]byte, n); rand.New(rand.NewSource(84)).Read(p); return p }
func digest(p []byte) ewf.Digests { h := newHashes(); h.write(p); return h.sum() }
func decoded(t *testing.T, r Result, format string) []byte {
	t.Helper()
	if format == "RAW" {
		p, e := os.ReadFile(r.Files[0])
		if e != nil {
			t.Fatal(e)
		}
		return p
	}
	f, e := ewf.Open(r.Files[0])
	if e != nil {
		t.Fatal(e)
	}
	defer f.Close()
	p, e := io.ReadAll(f)
	if e != nil {
		t.Fatal(e)
	}
	return p
}
func TestRoundTrip(t *testing.T) {
	for _, format := range []string{"RAW", "E01"} {
		t.Run(format, func(t *testing.T) {
			p := sample((1 << 20) + 512)
			q := request(t, format, len(p))
			q.SegmentSize = 256 << 10
			phases := map[string]int{}
			checks := 0
			r, e := Run(context.Background(), q, bytes.NewReader(p), Guards{Check: func(context.Context) error { checks++; return nil }, Final: noGuard},
				func(s string, n, total int64) error {
					if n < 0 || n > total {
						t.Fatal(n, total)
					}
					phases[s]++
					return nil
				}, isMedia)
			if e != nil {
				t.Fatal(e)
			}
			if r.State != "CompletedAndVerified" || !r.Verified || !r.SourceMatched || r.Bytes != int64(len(p)) || r.StreamHashes != digest(p) || r.ImageHashes != digest(p) {
				t.Fatalf("%+v", r)
			}
			if !bytes.Equal(decoded(t, r, format), p) {
				t.Fatal("decoded bytes differ")
			}
			if checks < 4 || phases["Acquiring"] == 0 || phases["Verifying"] == 0 || phases["Completing"] == 0 {
				t.Fatal(checks, phases)
			}
			if format == "E01" && len(r.Files) < 2 {
				t.Fatal("segmentation not exercised")
			}
			for _, path := range r.Files {
				if strings.Contains(path, ".partial.") {
					t.Fatal(path)
				}
			}
			report, e := os.ReadFile(r.ReportPath)
			if e != nil {
				t.Fatal(e)
			}
			s := string(report)
			for _, required := range []string{"GeckoFE Imager - Acquisition Report", "Session ID:              session-test\r\n\r\nCase Details\r\n------------\r\nCase Number:", "Read-back:               MATCH - image re-read from the destination disk", "Unique Description:      USB evidence", "Image Name:              Evidence-01", "COMPLETED AND VERIFIED", r.ImageHashes.SHA256} {
				if !strings.Contains(s, required) {
					t.Fatalf("missing %q:\n%s", required, s)
				}
			}
			if strings.Contains(s, "Segments:") || strings.Contains(s, "GeckoFE Go") {
				t.Fatal(s)
			}
			if format == "E01" {
				if !strings.Contains(s, "Maximum Segment Size:") {
					t.Fatal(s)
				}
				if verifier := os.Getenv("EWF_VERIFIER"); verifier != "" {
					out, e := exec.Command(verifier, "-q", "-d", "sha256", r.Files[0]).CombinedOutput()
					if e != nil || !strings.Contains(string(out), "ewfverify: SUCCESS") {
						t.Fatalf("%v\n%s", e, out)
					}
					for _, d := range []string{digest(p).MD5, digest(p).SHA1, digest(p).SHA256} {
						if !strings.Contains(strings.ToLower(string(out)), d) {
							t.Fatal("independent hash mismatch", string(out))
						}
					}
				}
			}
		})
	}
}

type faultySource struct {
	data   []byte
	sector int64
	fails  int
	calls  int
	err    error
}

func (s *faultySource) ReadAt(p []byte, off int64) (int, error) {
	if off <= s.sector && off+int64(len(p)) > s.sector {
		s.calls++
		if s.fails < 0 || s.calls <= s.fails {
			return 0, s.err
		}
	}
	return bytes.NewReader(s.data).ReadAt(p, off)
}
func TestReadPolicies(t *testing.T) {
	for _, format := range []string{"RAW", "E01"} {
		for _, policy := range []string{"strict", "recovery"} {
			for _, mode := range []string{"persistent", "transient", "non-media"} {
				t.Run(format+"/"+policy+"/"+mode, func(t *testing.T) {
					p := sample(8192)
					q := request(t, format, len(p))
					q.ReadPolicy = policy
					src := &faultySource{data: p, sector: 1024, fails: -1, err: mediaError}
					if mode == "transient" {
						src.fails = 2
					}
					if mode == "non-media" {
						src.err = io.ErrUnexpectedEOF
					}
					r, e := Run(context.Background(), q, src, allow, noProgress, isMedia)
					if policy == "strict" || mode == "non-media" {
						if e == nil || r.Verified || r.SourceMatched || r.ReadErrorAt == nil {
							t.Fatalf("%+v %v", r, e)
						}
						if src.calls != 1 {
							t.Fatal("retried strict/non-media error", src.calls)
						}
						return
					}
					if e != nil {
						t.Fatal(e)
					}
					expected := append([]byte(nil), p...)
					if mode == "persistent" {
						clear(expected[1024:1536])
						if r.State != "AcquiredWithReadErrors" || r.SourceMatched || !reflect.DeepEqual(r.Recovery, []ewf.SectorRange{{Start: 2, Count: 1}}) {
							t.Fatalf("%+v", r)
						}
						report, _ := os.ReadFile(r.ReportPath)
						if !strings.Contains(string(report), "NOT true source hashes") || !strings.Contains(string(report), "Logical sectors 2-2") {
							t.Fatal(string(report))
						}
					} else if !r.SourceMatched || len(r.Recovery) != 0 {
						t.Fatalf("%+v", r)
					}
					if src.calls != 3 {
						t.Fatal("expected bulk/isolation/one retry", src.calls)
					}
					if !bytes.Equal(decoded(t, r, format), expected) || r.StreamHashes != digest(expected) {
						t.Fatal("recovery output differs")
					}
				})
			}
		}
	}
	t.Run("single-sector-one-retry", func(t *testing.T) {
		p := sample(512)
		q := request(t, "RAW", len(p))
		q.ReadPolicy = "recovery"
		src := &faultySource{data: p, sector: 0, fails: -1, err: mediaError}
		r, e := Run(context.Background(), q, src, allow, noProgress, isMedia)
		if e != nil || src.calls != 2 || len(r.Recovery) != 1 {
			t.Fatal(r, e, src.calls)
		}
	})
}
func TestFailuresNeverVerify(t *testing.T) {
	for _, format := range []string{"RAW", "E01"} {
		for _, phase := range []string{"Acquiring", "Finalizing", "Verifying", "Completing"} {
			t.Run(format+"/"+phase, func(t *testing.T) {
				p := sample(8192)
				q := request(t, format, len(p))
				ctx, cancel := context.WithCancelCause(context.Background())
				defer cancel(nil)
				// Like the real controller, Check refuses once the run is cancelled;
				// the destination-only Final guard must still allow the report.
				controller := func(context.Context) error { return context.Cause(ctx) }
				r, e := Run(ctx, q, bytes.NewReader(p), Guards{Check: controller, Final: noGuard}, func(s string, _, _ int64) error {
					if s == phase {
						cancel(ErrUserCancelled)
						return context.Cause(ctx)
					}
					return nil
				}, isMedia)
				if !errors.Is(e, ErrUserCancelled) || r.Verified || r.SourceMatched || r.State != "Interrupted" {
					t.Fatal(r, e)
				}
				report, err := os.ReadFile(r.ReportPath)
				if err != nil || !strings.Contains(string(report), "INTERRUPTED - NOT VERIFIED") {
					t.Fatalf("interrupted run must leave a final report: %v\n%s", err, report)
				}
				for _, p := range r.Files {
					if !strings.Contains(p, ".partial.") {
						t.Fatal("premature promotion", p)
					}
				}
			})
		}
	}
}
func TestGuardsAndCollisions(t *testing.T) {
	p := sample(4096)
	q := request(t, "RAW", len(p))
	rejected := errors.New("controller rejected")
	r, e := Run(context.Background(), q, bytes.NewReader(p), Guards{Check: func(context.Context) error { return rejected }, Final: noGuard}, noProgress, isMedia)
	if !errors.Is(e, rejected) || r.ReportPath != "" {
		t.Fatal(r, e)
	}
	path := filepath.Join(q.OutputRoot, q.ImageName)
	if _, e := os.Stat(path); !errors.Is(e, os.ErrNotExist) {
		t.Fatal("created output before approval")
	}
	if e := os.Mkdir(path, 0700); e != nil {
		t.Fatal(e)
	}
	marker := filepath.Join(path, "keep.txt")
	os.WriteFile(marker, []byte("keep"), 0600)
	_, e = Run(context.Background(), q, bytes.NewReader(p), allow, noProgress, isMedia)
	if e == nil {
		t.Fatal("overwrote existing directory")
	}
	if b, e := os.ReadFile(marker); e != nil || string(b) != "keep" {
		t.Fatal("existing output changed")
	}
}
func TestVerificationDetectsCorruption(t *testing.T) {
	for _, format := range []string{"RAW", "E01"} {
		t.Run(format, func(t *testing.T) {
			p := sample(8192)
			q := request(t, format, len(p))
			corrupted := false
			r, e := Run(context.Background(), q, bytes.NewReader(p), allow, func(s string, n, _ int64) error {
				if s == "Verifying" && n == 0 && !corrupted {
					corrupted = true
					ext := ".raw"
					if format == "E01" {
						ext = ".E01"
					}
					path := filepath.Join(q.OutputRoot, q.ImageName, q.ImageName+".partial"+ext)
					f, err := os.OpenFile(path, os.O_WRONLY, 0)
					if err != nil {
						return err
					}
					_, err = f.WriteAt([]byte{0xff}, 0)
					return errors.Join(err, f.Close())
				}
				return nil
			}, isMedia)
			if e == nil || r.Verified || r.SourceMatched {
				t.Fatal(r, e)
			}
		})
	}
}
func TestReportPersistenceFailure(t *testing.T) {
	p := sample(4096)
	q := request(t, "RAW", len(p))
	r, e := Run(context.Background(), q, bytes.NewReader(p), allow, func(s string, _, _ int64) error {
		if s == "Completing" {
			path := filepath.Join(q.OutputRoot, q.ImageName, q.ImageName+".txt")
			if err := os.Remove(path); err != nil {
				return err
			}
			return os.Mkdir(path, 0700)
		}
		return nil
	}, isMedia)
	if e == nil || !strings.Contains(e.Error(), "report persistence failed") || r.Verified || r.SourceMatched {
		t.Fatal(r, e)
	}
}
func TestNameValidation(t *testing.T) {
	for _, name := range []string{"", "..", "CON", "con.txt", "LPT1", "disk.", "disk ", "a/b", "a\\b", "a:b", strings.Repeat("x", 81), "a\nb"} {
		if ValidateName(name) == nil {
			t.Fatal(name)
		}

	}
	for _, name := range []string{"disk", "Evidence 01", "my.disk", "console", "LPT10"} {
		if e := ValidateName(name); e != nil {
			t.Fatal(name, e)
		}
	}
}

type alternatingErrors struct{ data []byte }

func (s alternatingErrors) ReadAt(p []byte, off int64) (int, error) {
	if len(p) > 512 || off/512%2 == 0 {
		return 0, mediaError
	}
	return bytes.NewReader(s.data).ReadAt(p, off)
}

func TestRecoveryRangeLimit(t *testing.T) {
	p := sample(8193 * 512)
	q := request(t, "RAW", len(p))
	q.ReadPolicy = "recovery"
	r, e := Run(context.Background(), q, alternatingErrors{p}, allow, noProgress, isMedia)
	if e == nil || !strings.Contains(e.Error(), "4096 disjoint ranges") || r.Verified || len(r.Recovery) != 4096 || r.Bytes != 8192*512 {
		t.Fatalf("bytes=%d ranges=%d err=%v", r.Bytes, len(r.Recovery), e)
	}
}

func TestSafetyStopReported(t *testing.T) {
	for _, format := range []string{"RAW", "E01"} {
		t.Run(format, func(t *testing.T) {
			p := sample(8192)
			q := request(t, format, len(p))
			verifying := false
			check := func(context.Context) error {
				if verifying {
					return fmt.Errorf("%w: source read-only disk attribute was removed", ErrSafetyStop)
				}
				return nil
			}
			r, e := Run(context.Background(), q, bytes.NewReader(p), Guards{Check: check, Final: noGuard}, func(s string, _, _ int64) error {
				verifying = verifying || s == "Verifying"
				return nil
			}, isMedia)
			if !errors.Is(e, ErrSafetyStop) || r.Verified || r.State != "SafetyStop" {
				t.Fatal(r, e)
			}
			report, _ := os.ReadFile(r.ReportPath)
			if !strings.Contains(string(report), "STOPPED BY DISK SAFETY CHECK") {
				t.Fatal(string(report))
			}
		})
	}
}

func TestFinalGuardRejectsSuccess(t *testing.T) {
	p := sample(4096)
	q := request(t, "RAW", len(p))
	reject := false
	r, e := Run(context.Background(), q, bytes.NewReader(p), Guards{Check: noGuard, Final: func(context.Context) error {
		if reject {
			return errors.New("destination disconnected")
		}
		return nil
	}}, func(phase string, _, _ int64) error {
		if phase == "Completing" {
			reject = true
		}
		return nil
	}, isMedia)
	if e == nil || r.Verified || r.SourceMatched || r.State != "Failed" {
		t.Fatal(r, e)
	}
	report, _ := os.ReadFile(r.ReportPath)
	if strings.Contains(string(report), "COMPLETED AND VERIFIED") {
		t.Fatal(string(report))
	}
}

// A destination removed mid-acquisition cannot take the final report; it goes
// to the fallback folder and keeps the safety-stop status.
func TestRemovedDestinationReportFallback(t *testing.T) {
	p := sample(8192)
	q := request(t, "E01", len(p))
	q.FallbackReportDir = filepath.Join(t.TempDir(), "reports")
	removed := false
	check := func(context.Context) error {
		if removed {
			return fmt.Errorf("%w: destination disk is missing", ErrSafetyStop)
		}
		return nil
	}
	gone := func(context.Context) error {
		if removed {
			return errors.New("destination disconnected")
		}
		return nil
	}
	r, e := Run(context.Background(), q, bytes.NewReader(p), Guards{Check: check, Final: gone}, func(s string, _, _ int64) error {
		removed = removed || s == "Verifying"
		return nil
	}, isMedia)
	if !errors.Is(e, ErrSafetyStop) || r.State != "SafetyStop" || r.FallbackReport == "" || filepath.Dir(r.FallbackReport) != q.FallbackReportDir {
		t.Fatal(r, e)
	}
	report, err := os.ReadFile(r.FallbackReport)
	if err != nil {
		t.Fatal(err)
	}
	for _, want := range []string{"STOPPED BY DISK SAFETY CHECK - NOT VERIFIED", "Report Location:", "destination disconnected", "Evidence-01"} {
		if !strings.Contains(string(report), want) {
			t.Fatalf("%q missing:\n%s", want, report)
		}
	}
	// Without a fallback folder nothing else is written and the run still fails.
	q = request(t, "RAW", len(p))
	removed = false
	r, e = Run(context.Background(), q, bytes.NewReader(p), Guards{Check: check, Final: gone}, func(s string, _, _ int64) error {
		removed = removed || s == "Verifying"
		return nil
	}, isMedia)
	if e == nil || r.FallbackReport != "" {
		t.Fatal(r, e)
	}
}
