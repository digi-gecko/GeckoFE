// Package display holds the GeckoFE display rule and, on Windows, applies it: switch a
// large screen to 1920 wide at its native aspect ratio when the driver offers that mode,
// then set the system DPI for the resulting resolution, so every program started
// afterwards inherits one scale.
package display

import (
	"fmt"
	"math"
	"sort"
)

const (
	// TargetWidth is the width screens wider than it are switched to, if offered.
	TargetWidth = 1920
	// ReferenceWidth and ReferenceHeight are the resolution treated as 100%.
	ReferenceWidth  = 1536
	ReferenceHeight = 864
	MinimumPercent  = 100
	MaximumPercent  = 250
	StepPercent     = 25
)

// Mode is one display mode.
type Mode struct {
	Width        int `json:"width"`
	Height       int `json:"height"`
	BitsPerPixel int `json:"bitsPerPixel"`
	Frequency    int `json:"frequency"`
}

func (m Mode) String() string { return fmt.Sprintf("%dx%d @%dHz", m.Width, m.Height, m.Frequency) }

// Size is "WIDTHxHEIGHT", the form /mode takes.
func (m Mode) Size() string { return fmt.Sprintf("%dx%d", m.Width, m.Height) }

// ChooseMode returns the mode to switch to, or false to keep the native mode. Only a
// 1920-wide, 24-bit or deeper mode at the native aspect ratio is accepted, at its highest
// refresh rate; otherwise the DPI compensates.
func ChooseMode(native Mode, available []Mode) (Mode, bool) {
	if native.Width <= TargetWidth || native.Height <= 0 {
		return Mode{}, false
	}
	height := int(math.Round(TargetWidth * float64(native.Height) / float64(native.Width)))
	var best Mode
	found := false
	for _, m := range available {
		if m.BitsPerPixel >= 24 && m.Width == TargetWidth && abs(m.Height-height) <= 1 && (!found || m.Frequency > best.Frequency) {
			best, found = m, true
		}
	}
	return best, found
}

// ChooseDPIPercent is the scale for a resolution: 25% steps relative to 1536x864,
// clamped to 100-250%, so small screens are never enlarged.
func ChooseDPIPercent(width, height int) int {
	scale := math.Min(float64(width)/ReferenceWidth, float64(height)/ReferenceHeight)
	percent := int(math.Floor(scale*100/StepPercent)) * StepPercent
	return max(MinimumPercent, min(MaximumPercent, percent))
}

// DPISteps lists every scale a user may choose.
func DPISteps() []int {
	var steps []int
	for p := MinimumPercent; p <= MaximumPercent; p += StepPercent {
		steps = append(steps, p)
	}
	return steps
}

// Sizes lists the distinct sizes of 24-bit or deeper modes at least 1024 wide, largest first.
func Sizes(modes []Mode) []string {
	seen := map[string]bool{}
	var usable []Mode
	for _, m := range modes {
		if m.BitsPerPixel >= 24 && m.Width >= 1024 && !seen[m.Size()] {
			seen[m.Size()] = true
			usable = append(usable, m)
		}
	}
	sort.Slice(usable, func(i, j int) bool {
		if usable[i].Width != usable[j].Width {
			return usable[i].Width > usable[j].Width
		}
		return usable[i].Height > usable[j].Height
	})
	sizes := make([]string, len(usable))
	for i, m := range usable {
		sizes[i] = m.Size()
	}
	return sizes
}

func abs(v int) int {
	if v < 0 {
		return -v
	}
	return v
}
