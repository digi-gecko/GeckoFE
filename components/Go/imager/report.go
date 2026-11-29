package imager

import (
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"
)

const reportTitle = "GeckoFE Imager - Acquisition Report"

var statusText = map[string]string{
	"CompletedAndVerified":   "COMPLETED AND VERIFIED",
	"AcquiredWithReadErrors": "ACQUIRED WITH READ ERRORS",
	"Acquiring":              "IN PROGRESS - NOT VERIFIED",
	"Verifying":              "VERIFYING - NOT COMPLETED",
	"Interrupted":            "INTERRUPTED - NOT VERIFIED",
	"SafetyStop":             "STOPPED BY DISK SAFETY CHECK - NOT VERIFIED",
	"ReadError":              "SOURCE READ ERROR - NOT VERIFIED",
	"Failed":                 "FAILED - NOT VERIFIED",
}

func reportText(q Request, r Result) string {
	var b strings.Builder
	fmt.Fprintf(&b, "%s\n%s\n", reportTitle, strings.Repeat("=", len(reportTitle)))
	line := func(label string, value any) {
		text := strings.ReplaceAll(fmt.Sprint(value), "\r\n", "\n")
		text = strings.ReplaceAll(strings.ReplaceAll(text, "\r", "\n"), "\n", "\n                         ")
		fmt.Fprintf(&b, "%-24s %s\n", label+":", text)
	}
	heading := func(title string) {
		fmt.Fprintf(&b, "\n%s\n%s\n", title, strings.Repeat("-", len(title)))
	}
	line("Session ID", q.SessionID)

	heading("Case Details")
	line("Case Number", q.CaseNumber)
	line("Evidence Number", q.EvidenceNumber)
	line("Unique Description", q.UniqueDescription)
	line("Examiner", q.Examiner)
	line("Notes", q.Notes)

	heading("Source")
	line("Model", q.Source.Model)
	line("Serial Number", q.Source.Serial)
	line("Identity", q.Source.Identity)
	line("Logical Sector", fmt.Sprintf("%d bytes", q.Source.SectorSize))
	line("Source Size", fmt.Sprintf("%d bytes", q.Source.Size))
	if b := q.BitLocker; b != nil {
		line("Representation", "BitLocker-decrypted NTFS partition; NOT an encrypted physical-disk image")
		line("Partition Offset", fmt.Sprintf("%d bytes within physical source", b.Offset))
		line("Decrypted Size", fmt.Sprintf("%d bytes", b.Size))
		line("BitLocker Method", fmt.Sprintf("0x%04x", b.Method))
		line("Metadata SHA-256", b.Fingerprint)
		line("Virtualised Areas", "Original boot sectors remapped; BitLocker metadata and relocated boot storage zeroed")
	}
	if c := r.SourceChecks; c != nil {
		heading("Source Checks (before acquisition)")
		line("Hidden Areas (HPA/DCO)", c.HiddenAreas)
		line("Health", c.Health)
		if c.HealthDetails != "" {
			line("Health Details", c.HealthDetails)
		}
	}

	heading("Output")
	if q.SourceMode == "physical" {
		line("Destination Model", q.Destination.Model)
		line("Destination Serial", q.Destination.Serial)
		line("Destination Identity", q.Destination.Identity)
	}
	line("Directory", filepath.Dir(r.ReportPath))
	line("Image Name", q.ImageName)
	line("Format", q.Format)
	if q.Format == "E01" {
		line("Compression", q.Compression)
		if q.SingleFile {
			line("Maximum Segment Size", "Single file")
		} else {
			line("Maximum Segment Size", fmt.Sprintf("%d bytes (%.2f GiB)", q.SegmentSize, float64(q.SegmentSize)/(1<<30)))
		}
	} else {
		line("Maximum Segment Size", "Not applicable - unsegmented RAW")
	}
	policy := "Strict - stop on first source read error"
	if q.ReadPolicy == "recovery" {
		policy = "Retry - one additional attempt per failed logical sector, then substitute with zero if still unreadable"
	}
	line("Read Policy", policy)

	heading("Acquisition")
	line("Started", r.Started)
	line("Completed", r.Ended)
	line("Acquired Bytes", r.Bytes)
	var sectors uint64
	for _, v := range r.Recovery {
		sectors += v.Count
	}
	line("Substituted Sectors", sectors)
	for _, v := range r.Recovery {
		line("Recovered Range", fmt.Sprintf("Logical sectors %d-%d (count %d); zero-substituted", v.Start, v.Start+v.Count-1, v.Count))
	}
	if r.ReadErrorAt != nil {
		line("Read Error Bytes", fmt.Sprintf("%d-%d (the failing read; the bad sector lies within it)", *r.ReadErrorAt, *r.ReadErrorAt+max(1, r.ReadErrorLength)-1))
	}
	line("Errors", empty(r.Error, "None recorded"))
	if len(r.Recovery) > 0 {
		heading("Substituted Acquisition Hashes (NOT true source hashes)")
	} else {
		heading("Acquisition Hashes")
	}
	line("MD5", empty(r.StreamHashes.MD5, "Not completed"))
	line("SHA-1", empty(r.StreamHashes.SHA1, "Not completed"))
	line("SHA-256", empty(r.StreamHashes.SHA256, "Not completed"))

	heading("Verification")
	line("Image MD5", empty(r.ImageHashes.MD5, "Not completed"))
	line("Image SHA-1", empty(r.ImageHashes.SHA1, "Not completed"))
	line("Image SHA-256", empty(r.ImageHashes.SHA256, "Not completed"))
	verification := "NOT COMPLETED"
	if r.Verified {
		verification = "MATCH - image re-read from the destination disk, bypassing the Windows file cache"
	}
	line("Read-back", verification)
	match := "NOT ESTABLISHED"
	if r.SourceMatched {
		match = "YES - acquired data matches decoded image"
		if q.BitLocker != nil {
			match = "YES - decrypted partition stream matches decoded image; NOT ciphertext/source-disk hash equality"
		}
	} else if len(r.Recovery) > 0 {
		match = "NOT ESTABLISHED - unreadable sectors were substituted"
	}
	line("Exact Source Match", match)
	if q.VerifySource {
		line("Source Re-read", empty(r.SourceRecheck, "NOT COMPLETED"))
		if r.RecheckHashes != nil {
			line("Re-read SHA-256", r.RecheckHashes.SHA256)
		}
	} else {
		line("Source Re-read", "Not requested")
	}
	line("Final Status", empty(statusText[r.State], "INCOMPLETE - NOT VERIFIED"))
	if r.FallbackReport != "" {
		line("Report Location", "Written to "+r.FallbackReport+" because the output directory could not be reached; any report in the output directory is incomplete")
	}
	return b.String()
}

// writeFallbackReport writes the final report to q.FallbackReportDir under a
// new, timestamped name and records its path in r.
func writeFallbackReport(q Request, r *Result) error {
	if err := os.MkdirAll(q.FallbackReportDir, 0700); err != nil {
		return err
	}
	r.FallbackReport = filepath.Join(q.FallbackReportDir, q.ImageName+"-"+time.Now().UTC().Format("20060102-150405")+".txt")
	f, err := os.OpenFile(r.FallbackReport, os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
	if err != nil {
		r.FallbackReport = ""
		return err
	}
	err = writeAll(f, []byte(strings.ReplaceAll(reportText(q, *r), "\n", "\r\n")))
	if err = errors.Join(err, f.Sync(), f.Close()); err != nil {
		os.Remove(r.FallbackReport)
		r.FallbackReport = ""
	}
	return err
}

func empty(s, replacement string) string {
	if s == "" {
		return replacement
	}
	return s
}

func writeReport(q Request, r Result) error {
	f, err := os.CreateTemp(filepath.Dir(r.ReportPath), ".acquisition-report-*.tmp")
	if err != nil {
		return err
	}
	temp := f.Name()
	defer os.Remove(temp)
	p := []byte(strings.ReplaceAll(reportText(q, r), "\n", "\r\n"))
	if err := writeAll(f, p); err != nil {
		return errors.Join(err, f.Close())
	}
	syncErr := f.Sync()
	closeErr := f.Close()
	if err := errors.Join(syncErr, closeErr); err != nil {
		return err
	}
	return os.Rename(temp, r.ReportPath)
}

func writeAll(f *os.File, p []byte) error {
	n, err := f.Write(p)
	if err == nil && n != len(p) {
		err = fmt.Errorf("short report write")
	}
	return err
}
