//go:build windows

package disk

import (
	"fmt"
	"strings"
	"syscall"
	"testing"
)

// A disk still arriving says what to do, and other errors keep their code.
func TestDescribeError(t *testing.T) {
	if got := describeError(fmt.Errorf("cannot open disk 0: %w", errorNoSuchDevice)); !strings.Contains(got, "wait a moment, then press Refresh") || !strings.Contains(got, "Win32 433") {
		t.Fatal(got)
	}
	if got := describeError(fmt.Errorf("cannot open disk 0: %w", syscall.Errno(5))); !strings.HasSuffix(got, "(Win32 5)") {
		t.Fatal(got)
	}
}
