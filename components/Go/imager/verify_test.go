package imager

import (
	"bytes"
	"context"
	"os"
	"strings"
	"sync/atomic"
	"testing"
)

// changingSource returns different data once the first full pass has been read.
type changingSource struct {
	p     []byte
	reads atomic.Int64
}

func (c *changingSource) ReadAt(b []byte, off int64) (int, error) {
	n := copy(b, c.p[off:])
	if c.reads.Add(int64(n)) > int64(len(c.p)) && n > 0 {
		b[0] ^= 0xFF
	}
	return n, nil
}

func TestSourceRecheck(t *testing.T) {
	p := sample(64 << 10)
	q := request(t, "E01", len(p))
	q.VerifySource = true
	phases := map[string]bool{}
	r, err := Run(context.Background(), q, bytes.NewReader(p), allow, func(phase string, _, _ int64) error { phases[phase] = true; return nil }, isMedia)
	if err != nil || !strings.HasPrefix(r.SourceRecheck, "MATCH") || r.RecheckHashes == nil || *r.RecheckHashes != digest(p) || !phases["Rehashing"] {
		t.Fatal(r, err)
	}
	report, _ := os.ReadFile(r.ReportPath)
	if !strings.Contains(string(report), "Source Re-read:          MATCH") {
		t.Fatal(string(report))
	}
	q = request(t, "RAW", len(p))
	q.VerifySource = true
	r, err = Run(context.Background(), q, &changingSource{p: p}, allow, noProgress, isMedia)
	if err != nil || !r.Verified || !strings.HasPrefix(r.SourceRecheck, "DIFFERENT") {
		t.Fatal("a changed source was not reported:", r.SourceRecheck, err)
	}
	q = request(t, "RAW", len(p))
	r, _ = Run(context.Background(), q, bytes.NewReader(p), allow, noProgress, isMedia)
	if r.SourceRecheck != "" {
		t.Fatal("the source was re-read without being asked")
	}
	report, _ = os.ReadFile(r.ReportPath)
	if !strings.Contains(string(report), "Source Re-read:          Not requested") {
		t.Fatal(string(report))
	}
}

func TestSourceChecksReported(t *testing.T) {
	p := sample(8192)
	q := request(t, "RAW", len(p))
	q.Checks = &SourceChecks{HiddenAreas: "HPA hides 200 sectors (100.0 KiB)", HiddenFound: true, Health: "Warning", HealthDetails: "Pending (unstable) sectors: 8"}
	r, err := Run(context.Background(), q, bytes.NewReader(p), allow, noProgress, isMedia)
	if err != nil || r.SourceChecks == nil || r.SourceChecks.Health != "Warning" {
		t.Fatal(r, err)
	}
	report, _ := os.ReadFile(r.ReportPath)
	for _, want := range []string{"Source Checks (before acquisition)", "Hidden Areas (HPA/DCO):  HPA hides 200 sectors", "Health:                  Warning", "Pending (unstable) sectors: 8"} {
		if !strings.Contains(string(report), want) {
			t.Fatalf("%q missing:\n%s", want, report)
		}
	}
}

func TestVerifyImage(t *testing.T) {
	p := sample(200 << 10)
	noop := func(int64, int64) error { return nil }
	for _, format := range []string{"E01", "RAW"} {
		t.Run(format, func(t *testing.T) {
			q := request(t, format, len(p))
			r, err := Run(context.Background(), q, bytes.NewReader(p), allow, noProgress, isMedia)
			if err != nil {
				t.Fatal(err)
			}
			v, err := VerifyImage(context.Background(), r.Files[0], noop)
			if err != nil || !v.Verified || v.Computed != digest(p) || v.ReportMatch == nil || !*v.ReportMatch || v.Bytes != int64(len(p)) {
				t.Fatalf("%+v %v", v, err)
			}
			if format == "E01" && (v.StoredMatch == nil || !*v.StoredMatch || v.Metadata["c"] != "CASE-42") {
				t.Fatalf("E01 stored hashes or metadata: %+v", v)
			}
			// A report whose hashes differ makes the image fail verification.
			text, _ := os.ReadFile(v.Report)
			os.WriteFile(v.Report, bytes.Replace(text, []byte(digest(p).SHA256), []byte(strings.Repeat("0", 64)), 1), 0600)
			v, err = VerifyImage(context.Background(), r.Files[0], noop)
			if err != nil || v.Verified || *v.ReportMatch {
				t.Fatalf("a mismatching report was accepted: %+v %v", v, err)
			}
			// Without a report, a RAW image has nothing to compare with.
			os.Remove(v.Report)
			v, err = VerifyImage(context.Background(), r.Files[0], noop)
			if format == "RAW" && (err != nil || v.Verified || !strings.Contains(v.Error, "no recorded hashes")) {
				t.Fatalf("RAW without a report: %+v %v", v, err)
			}
			if format == "E01" && (err != nil || !v.Verified) {
				t.Fatalf("E01 without a report: %+v %v", v, err)
			}
		})
	}
	if _, err := VerifyImage(context.Background(), "relative.E01", noop); err == nil {
		t.Fatal("a relative path was accepted")
	}
}
