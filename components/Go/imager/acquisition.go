package imager

import (
	"context"
	"crypto/md5"
	"crypto/sha1"
	"crypto/sha256"
	"errors"
	"fmt"
	"hash"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"time"
	"unicode"
	"unicode/utf16"
	"unicode/utf8"

	"geckofe/disk"
	"geckofe/ewf"
)

const Version = "1.0"

var (
	// ErrUserCancelled is the cancellation cause for an operator-requested stop.
	ErrUserCancelled = errors.New("acquisition cancelled by the operator")
	// ErrSafetyStop marks a failed disk-safety check: a controller rejection,
	// disconnect or timeout, or a changed source or destination disk.
	ErrSafetyStop = errors.New("disk safety check failed")
)

type Device struct {
	Number     int    `json:"number"`
	Identity   string `json:"identity"`
	Model      string `json:"model"`
	Serial     string `json:"serial"`
	Size       int64  `json:"size"`
	SectorSize uint32 `json:"sectorSize"`
}

type Request struct {
	Protocol    int    `json:"protocol"`
	SourceMode  string `json:"sourceMode"` // file-test or physical
	SourcePath  string `json:"sourcePath"`
	Source      Device `json:"source"`
	Destination Device `json:"destination"`
	BootDisk    int    `json:"bootDisk"`
	// Inventory is every disk Disk Tool approved and the access each must keep;
	// physical acquisition checks it at every guard.
	Inventory         []disk.Expectation `json:"inventory"`
	OutputRoot        string             `json:"outputRoot"`
	ImageName         string             `json:"imageName"`
	Format            string             `json:"format"`     // RAW or E01
	ReadPolicy        string             `json:"readPolicy"` // strict (default) or recovery
	Compression       string             `json:"compression"`
	SegmentSize       int64              `json:"segmentSize"`
	SingleFile        bool               `json:"singleFile"`
	SessionID         string             `json:"sessionId"`
	CaseNumber        string             `json:"caseNumber"`
	EvidenceNumber    string             `json:"evidenceNumber"`
	UniqueDescription string             `json:"uniqueDescription"`
	Examiner          string             `json:"examiner"`
	Notes             string             `json:"notes"`
	// FallbackReportDir, if set, receives the final report when it cannot be
	// written to the destination (for example, the destination was removed).
	FallbackReportDir string `json:"fallbackReportDir,omitempty"`
	// VerifySource re-reads the whole source after the image is verified and compares its
	// hashes with the acquisition's, to show the source did not change (doubles the time).
	VerifySource bool `json:"verifySource,omitempty"`
	// Mode "verify" checks an existing image (ImagePath) instead of acquiring; see VerifyImage.
	Mode      string `json:"mode,omitempty"`
	ImagePath string `json:"imagePath,omitempty"`
	// Checks are the source's hidden-area and health checks, made before acquisition.
	Checks    *SourceChecks    `json:"-"`
	BitLocker *BitLockerSource `json:"bitLocker,omitempty"`
}

// BitLockerSource names a decrypted partition within the unchanged physical source.
// FVEK is delivered on stdin only and is never included in acquisition reports.
type BitLockerSource struct {
	Offset      int64  `json:"offset"`
	Size        int64  `json:"size"`
	Fingerprint string `json:"fingerprint"`
	FVEK        string `json:"fvek,omitempty"`
	Method      uint16 `json:"method,omitempty"`
}

func (q Request) StreamSize() int64 {
	if q.BitLocker != nil {
		return q.BitLocker.Size
	}
	return q.Source.Size
}

// SourceChecks are what the source disk reported about itself before it was read.
type SourceChecks struct {
	HiddenAreas   string `json:"hiddenAreas"`
	HiddenFound   bool   `json:"hiddenFound"`
	Health        string `json:"health"`
	HealthDetails string `json:"healthDetails"`
}

type Result struct {
	State         string            `json:"state"`
	Started       string            `json:"started"`
	Ended         string            `json:"ended"`
	Bytes         int64             `json:"bytes"`
	ExpectedBytes int64             `json:"expectedBytes"`
	StreamHashes  ewf.Digests       `json:"streamHashes"`
	ImageHashes   ewf.Digests       `json:"imageHashes"`
	Recovery      []ewf.SectorRange `json:"recovery"`
	// ReadErrorAt and ReadErrorLength give the byte range of the read that
	// failed; a failed bulk read cannot locate the bad sector more precisely.
	ReadErrorAt     *int64 `json:"readErrorAt,omitempty"`
	ReadErrorLength int64  `json:"readErrorLength,omitempty"`
	Verified        bool   `json:"verified"`
	SourceMatched   bool   `json:"sourceMatched"`
	ReportPath      string `json:"reportPath"`
	// FallbackReport is the final report's path when it went to FallbackReportDir.
	FallbackReport string   `json:"fallbackReport,omitempty"`
	Files          []string `json:"files"`
	// SourceChecks are copied from the request for the controller's display.
	SourceChecks *SourceChecks `json:"sourceChecks,omitempty"`
	// SourceRecheck is the outcome of VerifySource ("MATCH - ...", "DIFFERENT - ...",
	// "NOT COMPLETED - ..."), empty when not requested; RecheckHashes are its digests.
	SourceRecheck string       `json:"sourceRecheck,omitempty"`
	RecheckHashes *ewf.Digests `json:"recheckHashes,omitempty"`
	Error         string       `json:"error,omitempty"`
}

// Guard returns nil when acquisition may continue.
type Guard func(context.Context) error

// Guards are the safety checks Run performs.
type Guards struct {
	// Check validates controller permission, unchanged disk identities and
	// source protection/destination mapping. It runs before output,
	// periodically during acquisition and verification, and before promotion.
	Check Guard
	// Final validates only the destination before the final or failure report
	// is written. It runs after cancellation too, so it must not depend on the
	// controller or on the acquisition context still being live.
	Final Guard
}

type Progress func(phase string, bytes, total int64) error

type hashes struct{ md5, sha1, sha256 hash.Hash }

func newHashes() hashes         { return hashes{md5.New(), sha1.New(), sha256.New()} }
func (h hashes) write(p []byte) { h.md5.Write(p); h.sha1.Write(p); h.sha256.Write(p) }
func (h hashes) sum() ewf.Digests {
	return ewf.Digests{MD5: fmt.Sprintf("%x", h.md5.Sum(nil)), SHA1: fmt.Sprintf("%x", h.sha1.Sum(nil)), SHA256: fmt.Sprintf("%x", h.sha256.Sum(nil))}
}

var reserved = regexp.MustCompile(`(?i)^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])$`)

func ValidateName(name string) error {
	if name == "" || len(utf16.Encode([]rune(name))) > 80 || !utf8.ValidString(name) || strings.TrimSpace(name) == "" ||
		strings.ContainsAny(name, `<>:"/\|?*`) || strings.HasSuffix(name, ".") || strings.HasSuffix(name, " ") ||
		reserved.MatchString(strings.Split(name, ".")[0]) {
		return fmt.Errorf("Image Name must be a valid Windows filename stem (up to 80 characters)")
	}
	for _, r := range name {
		if r < 32 {
			return fmt.Errorf("Image Name contains a control character")
		}
	}
	return nil
}

// printable replaces control characters in device-reported text, which E01
// headers and the report cannot store.
func printable(s string) string {
	return strings.TrimSpace(strings.Map(func(r rune) rune {
		if unicode.IsControl(r) || r == utf8.RuneError {
			return ' '
		}
		return r
	}, s))
}

func normalize(q Request) (Request, ewf.Compression, error) {
	if q.Protocol != 1 {
		return q, 0, fmt.Errorf("unsupported protocol: %d", q.Protocol)
	}
	if err := ValidateName(q.ImageName); err != nil {
		return q, 0, err
	}
	if q.Format != "RAW" && q.Format != "E01" {
		return q, 0, fmt.Errorf("format must be RAW or E01")
	}
	if q.ReadPolicy == "" {
		q.ReadPolicy = "strict"
	}
	if q.ReadPolicy != "strict" && q.ReadPolicy != "recovery" {
		return q, 0, fmt.Errorf("invalid read policy")
	}
	if q.Source.Size <= 0 || (q.Source.SectorSize != 512 && q.Source.SectorSize != 4096) ||
		q.Source.Size%int64(q.Source.SectorSize) != 0 {
		return q, 0, fmt.Errorf("invalid source geometry")
	}
	if b := q.BitLocker; b != nil {
		if b.Offset < 0 || b.Size <= 0 || b.Offset > q.Source.Size-b.Size ||
			b.Offset%int64(q.Source.SectorSize) != 0 || b.Size%int64(q.Source.SectorSize) != 0 || len(b.Fingerprint) != 64 {
			return q, 0, fmt.Errorf("invalid BitLocker partition geometry or metadata fingerprint")
		}
		if q.ReadPolicy != "strict" {
			return q, 0, fmt.Errorf("BitLocker decrypted acquisition currently requires Strict reads; no ciphertext recovery or silent substitution is supported")
		}
	}
	if !filepath.IsAbs(q.OutputRoot) {
		return q, 0, fmt.Errorf("absolute OutputRoot required")
	}
	if q.FallbackReportDir != "" && !filepath.IsAbs(q.FallbackReportDir) {
		return q, 0, fmt.Errorf("absolute FallbackReportDir required")
	}
	for _, value := range []string{q.SessionID, q.CaseNumber, q.EvidenceNumber, q.Examiner, q.UniqueDescription} {
		if strings.TrimSpace(value) == "" || strings.ContainsAny(value, "\r\n\t") {
			return q, 0, fmt.Errorf("single-line session/case/evidence/examiner/description values required")
		}
	}
	if len(q.Notes) > 128<<10 || strings.ContainsAny(q.Notes, "\r\n\t") {
		return q, 0, fmt.Errorf("notes must be a single line of at most 128 KiB")
	}
	q.Source.Model, q.Source.Serial = printable(q.Source.Model), printable(q.Source.Serial)
	q.Destination.Model, q.Destination.Serial = printable(q.Destination.Model), printable(q.Destination.Serial)
	if q.SegmentSize == 0 {
		q.SegmentSize = ewf.DefaultSegmentSize
	}
	if q.SegmentSize < ewf.MinimumSegmentSize {
		return q, 0, fmt.Errorf("invalid segment size")
	}
	var compression ewf.Compression
	switch q.Compression {
	case "", "balanced":
		q.Compression = "balanced"
		compression = ewf.Balanced
	case "fast":
		compression = ewf.Fast
	case "best":
		compression = ewf.Best
	case "none":
		compression = ewf.Uncompressed
	default:
		return q, 0, fmt.Errorf("invalid compression")
	}
	return q, compression, nil
}

func noLinks(path string) error {
	for p := filepath.Clean(path); ; p = filepath.Dir(p) {
		info, err := os.Lstat(p)
		if err != nil {
			return err
		}
		if !info.IsDir() || info.Mode()&os.ModeSymlink != 0 {
			return fmt.Errorf("output ancestor is not an ordinary directory: %s", p)
		}
		if err := rejectReparse(p); err != nil {
			return err
		}
		if filepath.Dir(p) == p {
			break
		}
	}
	return nil
}

// finalState classifies a failed run for the report.
func finalState(result Result, runErr error) string {
	switch {
	case result.ReadErrorAt != nil:
		return "ReadError"
	case errors.Is(runErr, ErrSafetyStop):
		return "SafetyStop"
	case errors.Is(runErr, ErrUserCancelled), errors.Is(runErr, context.Canceled):
		return "Interrupted"
	default:
		return "Failed"
	}
}

// sourceGone is the plain message for a source disk that went away mid-acquisition, read at byte at.
func sourceGone(at int64, err error) error {
	return fmt.Errorf("the source disk disconnected during the acquisition, at byte %d (it may have lost power: check the cable, any USB hub and the charger). "+
		"The partial image was kept but is not verified. Reconnect the disk, press Refresh and start a new acquisition. (%w)", at, err)
}

// Run never opens disks itself: the production adapter supplies a read-only
// handle and Guards. Tests supply synthetic ReaderAt sources. No read failure
// is recoverable unless the adapter explicitly classifies it as a media error.
func Run(ctx context.Context, request Request, source io.ReaderAt, guards Guards, progress Progress, recoverable func(error) bool) (result Result, runErr error) {
	q, compression, err := normalize(request)
	if err != nil {
		return result, err
	}
	if source == nil || guards.Check == nil || guards.Final == nil || progress == nil || recoverable == nil {
		return result, fmt.Errorf("source, guards, progress and read-error classifier required")
	}
	started := time.Now()
	result = Result{State: "Acquiring", Started: started.UTC().Format(time.RFC3339), ExpectedBytes: q.StreamSize(), SourceChecks: q.Checks}
	if err := ctx.Err(); err != nil {
		return result, err
	}
	if err := guards.Check(ctx); err != nil {
		return result, err
	}
	if err := noLinks(q.OutputRoot); err != nil {
		return result, err
	}
	directory := filepath.Join(q.OutputRoot, q.ImageName)
	if err := os.Mkdir(directory, 0700); err != nil {
		return result, fmt.Errorf("create new acquisition directory: %w", err)
	}
	if err := noLinks(directory); err != nil {
		return result, err
	}
	result.ReportPath = filepath.Join(directory, q.ImageName+".txt")
	defer func() {
		if runErr != nil {
			if cause := context.Cause(ctx); cause != nil && !errors.Is(runErr, cause) {
				runErr = errors.Join(runErr, cause)
			}
			result.Verified, result.SourceMatched = false, false
			result.Error = runErr.Error()
			result.State = finalState(result, runErr)
		}
		result.Ended = time.Now().UTC().Format(time.RFC3339)
		// Recheck the destination before writing the final or failure report,
		// even after cancellation, so an interrupted run still records its state.
		safetyErr := guards.Final(context.WithoutCancel(ctx))
		if safetyErr == nil {
			safetyErr = noLinks(directory)
		}
		reportErr := safetyErr
		if reportErr != nil {
			runErr = errors.Join(runErr, fmt.Errorf("final report safety check failed: %w", reportErr))
		} else if reportErr = writeReport(q, result); reportErr != nil {
			runErr = errors.Join(runErr, fmt.Errorf("report persistence failed: %w", reportErr))
		}
		if reportErr == nil {
			return
		}
		if result.State != "SafetyStop" {
			result.State = "Failed"
		}
		result.Verified, result.SourceMatched = false, false
		result.Error = runErr.Error()
		if q.FallbackReportDir != "" {
			if err := writeFallbackReport(q, &result); err != nil {
				runErr = errors.Join(runErr, fmt.Errorf("fallback report failed: %w", err))
				result.Error = runErr.Error()
			}
		}
	}()
	if err := writeReport(q, result); err != nil {
		return result, err
	}
	partial := filepath.Join(directory, q.ImageName+".partial")
	var raw *os.File
	var writer *ewf.Writer
	if q.Format == "RAW" {
		raw, err = os.OpenFile(partial+".raw", os.O_CREATE|os.O_EXCL|os.O_WRONLY, 0600)
		if err == nil {
			result.Files = []string{partial + ".raw"}
		}
	} else {
		writer, err = ewf.NewWriter(ctx, ewf.Options{
			BasePath: partial, Size: q.StreamSize(), SectorSize: q.Source.SectorSize,
			Compression: compression, SegmentSize: q.SegmentSize, SingleFile: q.SingleFile,
			Recovery: q.ReadPolicy == "recovery",
			Acquired: started,
			Metadata: ewf.Metadata{"c": q.CaseNumber, "n": q.EvidenceNumber, "a": q.UniqueDescription, "e": q.Examiner, "t": q.Notes, "md": q.Source.Model, "sn": q.Source.Serial, "av": "GeckoFE Imager " + Version, "ov": operatingSystem()},
		})
	}
	if err != nil {
		return result, err
	}
	defer func() {
		if raw != nil {
			runErr = errors.Join(runErr, raw.Close())
		}
		if writer != nil {
			result.Files = writer.Paths()
			// After a failed Close the writer reports that same failure again.
			if err := writer.Abort(); err != nil && !errors.Is(err, ewf.ErrAborted) && !errors.Is(runErr, err) {
				runErr = errors.Join(runErr, err)
			}
		}
	}()
	lastGuard := time.Now()
	update := func(phase string, bytes int64, force bool) error {
		if err := ctx.Err(); err != nil {
			return err
		}
		if force || time.Since(lastGuard) >= time.Second {
			if err := guards.Check(ctx); err != nil {
				return err
			}
			if err := noLinks(directory); err != nil {
				return err
			}
			lastGuard = time.Now()
		}
		return progress(phase, bytes, q.StreamSize())
	}
	// RAW output is hashed here; the E01 writer hashes everything it is given.
	h := newHashes()
	write := func(p []byte, recovered bool) error {
		start := uint64(result.Bytes) / uint64(q.Source.SectorSize)
		count := uint64(len(p)) / uint64(q.Source.SectorSize)
		merge := false
		if n := len(result.Recovery); n > 0 {
			merge = result.Recovery[n-1].Start+result.Recovery[n-1].Count == start
		}
		if recovered && !merge && len(result.Recovery) == ewf.MaxRecoveryRanges {
			return fmt.Errorf("recovery exceeds %d disjoint ranges", ewf.MaxRecoveryRanges)
		}
		if recovered && writer != nil {
			n, err := writer.WriteRecoveredSectors(count)
			if err != nil {
				return err
			}
			if n != int64(len(p)) {
				return io.ErrShortWrite
			}
		} else {
			var out io.Writer = raw
			if writer != nil {
				out = writer
			}
			n, err := out.Write(p)
			if err != nil {
				return err
			}
			if n != len(p) {
				return io.ErrShortWrite
			}
		}
		if raw != nil {
			h.write(p)
		}
		result.Bytes += int64(len(p))
		if recovered {
			if merge {
				result.Recovery[len(result.Recovery)-1].Count += count
			} else {
				result.Recovery = append(result.Recovery, ewf.SectorRange{Start: start, Count: count})
			}
		}
		return nil
	}
	buffer := make([]byte, 4<<20)
	sector := int(q.Source.SectorSize)
	for result.Bytes < q.StreamSize() {
		if err := update("Acquiring", result.Bytes, false); err != nil {
			return result, err
		}
		offset := result.Bytes
		p := buffer[:min(int64(len(buffer)), q.StreamSize()-offset)]
		n, readErr := source.ReadAt(p, offset)
		if n == len(p) && readErr == nil {
			if err := write(p, false); err != nil {
				return result, err
			}
			continue
		}
		if readErr == nil {
			readErr = io.ErrUnexpectedEOF
		}
		if q.ReadPolicy == "strict" || !recoverable(readErr) {
			at := offset + int64(max(0, n))
			result.ReadErrorAt = &at
			result.ReadErrorLength = int64(len(p) - max(0, n))
			if IsSourceGone(readErr) {
				return result, sourceGone(at, readErr)
			}
			return result, fmt.Errorf("source read failed in bytes %d-%d: %w", at, at+result.ReadErrorLength-1, readErr)
		}
		// A failed bulk read is not trusted. Isolate each logical sector,
		// then permit exactly one additional attempt on a failed sector.
		for at := 0; at < len(p); at += sector {
			if err := update("Acquiring", result.Bytes, false); err != nil {
				return result, err
			}
			b := p[at : at+sector]
			bad := false
			attempts := 2
			if len(p) == sector {
				attempts = 1 // The initial read already isolated this sector.
			}
			for attempt := 0; attempt < attempts; attempt++ {
				n, e := source.ReadAt(b, offset+int64(at))
				if n == len(b) && e == nil {
					bad = false
					break
				}
				if e == nil {
					e = io.ErrUnexpectedEOF
				}
				if !recoverable(e) {
					x := offset + int64(at)
					result.ReadErrorAt = &x
					result.ReadErrorLength = int64(sector)
					if IsSourceGone(e) {
						return result, sourceGone(x, e)
					}
					return result, fmt.Errorf("source sector read failed at byte %d: %w", x, e)
				}
				bad = true
			}
			if bad {
				clear(b)
			}
			if err := write(b, bad); err != nil {
				return result, err
			}
		}
	}
	if err := update("Finalizing", result.Bytes, true); err != nil {
		return result, err
	}
	if raw != nil {
		syncErr := raw.Sync()
		closeErr := raw.Close()
		raw = nil
		if err := errors.Join(syncErr, closeErr); err != nil {
			return result, err
		}
		result.StreamHashes = h.sum()
	} else {
		if err := writer.Close(); err != nil {
			return result, err
		}
		result.Files = writer.Paths()
		written, err := writer.Result()
		writer = nil
		if err != nil {
			return result, err
		}
		if written.Bytes != result.Bytes || !sameRanges(written.Recovery, result.Recovery) {
			return result, fmt.Errorf("E01 writer totals differ from acquisition")
		}
		result.StreamHashes = written.Digests
	}
	result.State = "Verifying"
	if err := writeReport(q, result); err != nil {
		return result, err
	}
	if err := update("Verifying", 0, true); err != nil {
		return result, err
	}
	// Read-back bypasses the operating-system cache so it re-reads the
	// destination device rather than the pages just written.
	if q.Format == "E01" {
		r, e := ewf.OpenContext(ctx, result.Files[0], ewf.ReadOptions{Open: func(path string) (ewf.SegmentReader, error) { return openUncached(path) }})
		if e != nil {
			return result, e
		}
		verified, e := r.VerifyWithProgress(ctx, &result.StreamHashes, 4, func(n int64) error { return update("Verifying", n, false) })
		e = errors.Join(e, r.Close())
		if e != nil {
			return result, e
		}
		result.ImageHashes = verified.Digests
		if !sameRanges(r.RecoveryRanges(), result.Recovery) {
			return result, fmt.Errorf("E01 recovery records differ from acquisition")
		}
	} else {
		d, e := verifyRaw(ctx, result.Files[0], q.StreamSize(), func(n int64) error { return update("Verifying", n, false) })
		if e != nil {
			return result, e
		}
		result.ImageHashes = d
		if d != result.StreamHashes {
			return result, fmt.Errorf("RAW read-back digests differ from acquisition")
		}
	}
	if q.VerifySource {
		if err := recheckSource(source, q, &result, update); err != nil {
			return result, err
		}
	}
	if err := update("Completing", q.StreamSize(), true); err != nil {
		return result, err
	}
	for i, path := range result.Files {
		name := q.ImageName + strings.TrimPrefix(filepath.Base(path), q.ImageName+".partial")
		target := filepath.Join(directory, name)
		// The fresh session directory is exclusively owned by this acquisition.
		if _, err := os.Lstat(target); !errors.Is(err, os.ErrNotExist) {
			return result, fmt.Errorf("final output collision: %s", target)
		}
		if err := os.Rename(path, target); err != nil {
			return result, err
		}
		result.Files[i] = target
	}
	result.Verified = true
	result.SourceMatched = len(result.Recovery) == 0
	result.State = "CompletedAndVerified"
	if !result.SourceMatched {
		result.State = "AcquiredWithReadErrors"
	}
	return result, nil
}

// recheckSource reads the whole source again and compares its hashes with the acquisition's.
// A read failure is recorded, not fatal: the image is already verified. Safety checks and
// cancellation still stop the acquisition, as they do while acquiring.
func recheckSource(source io.ReaderAt, q Request, result *Result, update func(string, int64, bool) error) error {
	if len(result.Recovery) > 0 {
		result.SourceRecheck = "NOT COMPARED - unreadable sectors were substituted during acquisition, so the hashes cannot match"
		return nil
	}
	h := newHashes()
	buffer := make([]byte, 4<<20)
	for at := int64(0); at < q.StreamSize(); {
		if err := update("Rehashing", at, false); err != nil {
			return err
		}
		p := buffer[:min(int64(len(buffer)), q.StreamSize()-at)]
		n, err := source.ReadAt(p, at)
		if n != len(p) || err != nil {
			if err == nil {
				err = io.ErrUnexpectedEOF
			}
			result.SourceRecheck = fmt.Sprintf("NOT COMPLETED - the source could not be read again at byte %d: %v", at+int64(max(0, n)), err)
			return nil
		}
		h.write(p)
		at += int64(len(p))
	}
	d := h.sum()
	result.RecheckHashes = &d
	if d == result.StreamHashes {
		result.SourceRecheck = "MATCH - the source read again after acquisition has the same MD5, SHA-1 and SHA-256"
	} else {
		result.SourceRecheck = "DIFFERENT - the source read again after acquisition has different hashes: it changed or reads inconsistently"
	}
	return update("Rehashing", q.StreamSize(), true)
}

func sameRanges(a, b []ewf.SectorRange) bool {
	if len(a) != len(b) {
		return false
	}
	for i := range a {
		if a[i] != b[i] {
			return false
		}
	}
	return true
}

// physicalDrivePath is the device path of a physical disk, as the C# controller sends it.
func physicalDrivePath(number int) string { return `\\.\PhysicalDrive` + strconv.Itoa(number) }
