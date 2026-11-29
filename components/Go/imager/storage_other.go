//go:build !windows

package imager

import (
	"errors"
	"os"
	"runtime"
)

func rejectReparse(string) error { return nil }
func OpenPhysical(Request) (*os.File, Guards, error) {
	return nil, Guards{}, errors.New("physical acquisition requires Windows")
}
func IsMediaReadError(error) bool { return false }
func IsSourceGone(error) bool     { return false }
func CheckSource(Request) *SourceChecks {
	return &SourceChecks{HiddenAreas: "Not checked: requires Windows", Health: "Unavailable"}
}

// cachedFile is the portable read-back fallback; only Windows bypasses the cache.
type cachedFile struct{ *os.File }

func (cachedFile) alignment() int { return 1 }

func openUncached(path string) (cachedFile, error) {
	f, err := os.Open(path)
	return cachedFile{f}, err
}

func operatingSystem() string { return runtime.GOOS + " (" + runtime.GOARCH + ")" }
