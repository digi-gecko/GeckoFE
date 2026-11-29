package imager

import (
	"context"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"regexp"
	"strings"

	"geckofe/ewf"
)

// VerifyResult is the outcome of checking an existing image (Request.Mode "verify").
type VerifyResult struct {
	Image      string      `json:"image"`
	Format     string      `json:"format"`
	Bytes      int64       `json:"bytes"`
	SectorSize uint32      `json:"sectorSize,omitempty"`
	Computed   ewf.Digests `json:"computed"`
	// Stored are the hashes an E01 records; StoredMatch compares them with Computed.
	Stored      *ewf.Digests `json:"stored,omitempty"`
	StoredMatch *bool        `json:"storedMatch,omitempty"`
	// Report is the acquisition report beside the image (<name>.txt), if any, and the hashes
	// it records; ReportMatch compares them with Computed.
	Report       string       `json:"report,omitempty"`
	ReportHashes *ewf.Digests `json:"reportHashes,omitempty"`
	ReportMatch  *bool        `json:"reportMatch,omitempty"`
	// SubstitutedSectors are zero-filled unreadable sectors recorded in an E01.
	SubstitutedSectors uint64            `json:"substitutedSectors"`
	Metadata           map[string]string `json:"metadata,omitempty"`
	// Verified is true when the whole image was read and every recorded hash matched.
	Verified bool   `json:"verified"`
	Error    string `json:"error,omitempty"`
}

var reportDigest = map[string]*regexp.Regexp{
	"MD5":    regexp.MustCompile(`(?m)^MD5:\s+([0-9a-f]{32})\s*$`),
	"SHA1":   regexp.MustCompile(`(?m)^SHA-1:\s+([0-9a-f]{40})\s*$`),
	"SHA256": regexp.MustCompile(`(?m)^SHA-256:\s+([0-9a-f]{64})\s*$`),
}

// reportHashes reads the acquisition hashes from a GeckoFE acquisition report, or nil.
func reportHashes(text string) *ewf.Digests {
	var found [3]string
	for i, name := range []string{"MD5", "SHA1", "SHA256"} {
		m := reportDigest[name].FindStringSubmatch(text)
		if m == nil {
			return nil
		}
		found[i] = m[1]
	}
	return &ewf.Digests{MD5: found[0], SHA1: found[1], SHA256: found[2]}
}

// VerifyImage reads a whole RAW or E01 image, bypassing the file cache, and compares its
// hashes with those the image stores (E01) and those in its acquisition report, if present.
// An image that differs is reported in the result, not as an error.
func VerifyImage(ctx context.Context, path string, progress func(done, total int64) error) (VerifyResult, error) {
	result := VerifyResult{Image: path}
	if !filepath.IsAbs(path) || strings.HasPrefix(path, `\\`) {
		return result, errors.New("an absolute local image path is required")
	}
	info, err := os.Stat(path)
	if err != nil {
		return result, err
	}
	if !info.Mode().IsRegular() {
		return result, errors.New("the image is not an ordinary file")
	}
	if strings.EqualFold(filepath.Ext(path), ".E01") {
		result.Format = "E01"
		r, err := ewf.OpenContext(ctx, path, ewf.ReadOptions{Open: func(p string) (ewf.SegmentReader, error) { return openUncached(p) }})
		if err != nil {
			return result, fmt.Errorf("the E01 image cannot be opened: %w", err)
		}
		defer r.Close()
		result.Bytes, result.SectorSize = r.Size(), r.SectorSize()
		stored := r.StoredDigests()
		result.Stored = &stored
		for _, v := range r.RecoveryRanges() {
			result.SubstitutedSectors += v.Count
		}
		result.Metadata = map[string]string(r.Metadata())
		v, err := r.VerifyWithProgress(ctx, nil, 4, func(n int64) error { return progress(n, result.Bytes) })
		switch {
		case errors.Is(err, ewf.ErrIntegrity):
			// The data was read; it does not match what the image recorded.
			match := false
			result.StoredMatch = &match
		case err != nil:
			return result, err
		default:
			match := true
			result.StoredMatch = &match
		}
		result.Computed = v.Digests
	} else {
		result.Format = "RAW"
		result.Bytes = info.Size()
		d, err := verifyRaw(ctx, path, info.Size(), func(n int64) error { return progress(n, result.Bytes) })
		if err != nil {
			return result, err
		}
		result.Computed = d
	}
	report := strings.TrimSuffix(path, filepath.Ext(path)) + ".txt"
	if text, err := os.ReadFile(report); err == nil {
		result.Report = report
		if hashes := reportHashes(string(text)); hashes != nil {
			result.ReportHashes = hashes
			match := *hashes == result.Computed
			result.ReportMatch = &match
		}
	}
	result.Verified = (result.StoredMatch == nil || *result.StoredMatch) && (result.ReportMatch == nil || *result.ReportMatch) &&
		(result.StoredMatch != nil || result.ReportMatch != nil)
	if !result.Verified {
		switch {
		case result.StoredMatch == nil && result.ReportMatch == nil:
			result.Error = "no recorded hashes to compare with (a RAW image without its acquisition report): the hashes above are newly calculated"
		default:
			result.Error = "the image does not match its recorded hashes"
		}
	}
	return result, nil
}
