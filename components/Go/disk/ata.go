package disk

import (
	"encoding/binary"
	"fmt"
	"strings"
)

// HiddenAreas reports whether a disk hides sectors from the host with a Host Protected Area
// (HPA) or a Device Configuration Overlay (DCO). Only ATA (SATA) disks have them; they are
// read with ATA commands that never change the disk (IDENTIFY DEVICE, READ NATIVE MAX
// ADDRESS EXT, DEVICE CONFIGURATION IDENTIFY), directly or through a USB bridge (SAT).
type HiddenAreas struct {
	// Checked is false when the disk could not be asked (NVMe, a bridge without ATA
	// pass-through, or an error); Detail says why.
	Checked bool
	// UserSectors is what the host can address; NativeSectors the native maximum; DcoSectors
	// the factory maximum. Zero when not reported.
	UserSectors, NativeSectors, DcoSectors uint64
	HPA, DCO                               bool
	// Unread names a check the disk supports but that could not be read (often a USB bridge
	// that does not return the ATA registers): "None" cannot be claimed while it is set.
	Unread string
	Detail string
	// Text is Summary for the disk's sector size, for the C# tools.
	Text string
}

// Summary is one line for the disk list and the acquisition report.
func (h HiddenAreas) Summary(sectorSize int) string {
	if !h.Checked {
		return "Not checked: " + h.Detail
	}
	var parts []string
	if h.HPA {
		parts = append(parts, fmt.Sprintf("HPA hides %d sectors (%s)", h.NativeSectors-h.UserSectors, size(int64(h.NativeSectors-h.UserSectors)*int64(sectorSize))))
	}
	if h.DCO {
		top := max(h.NativeSectors, h.UserSectors)
		parts = append(parts, fmt.Sprintf("DCO hides %d sectors (%s)", h.DcoSectors-top, size(int64(h.DcoSectors-top)*int64(sectorSize))))
	}
	if h.Unread != "" {
		parts = append(parts, "Unknown: "+h.Unread+" could not be read, so hidden sectors cannot be ruled out. Connect the disk directly by SATA, or through another dock, to check")
	}
	if !h.HPA && !h.DCO {
		if h.Unread != "" {
			return strings.Join(parts, "; ") + fmt.Sprintf(" (%d user-addressable sectors)", h.UserSectors)
		}
		return fmt.Sprintf("None (%d user-addressable sectors)", h.UserSectors)
	}
	return strings.Join(parts, "; ") + fmt.Sprintf(". The host sees %d of %d sectors; only those are acquired", h.UserSectors, max(h.NativeSectors, h.DcoSectors, h.UserSectors))
}

// Health is a disk's own report of its condition (SMART for ATA, the health log for NVMe).
type Health struct {
	// Status is "OK", "Warning", "Failing" or "Unavailable".
	Status string
	// Details has one finding per line.
	Details string
}

func size(bytes int64) string {
	switch {
	case bytes >= 1<<30:
		return fmt.Sprintf("%.1f GiB", float64(bytes)/(1<<30))
	case bytes >= 1<<20:
		return fmt.Sprintf("%.1f MiB", float64(bytes)/(1<<20))
	default:
		return fmt.Sprintf("%d bytes", bytes)
	}
}

// identifyWord reads a 16-bit word of an IDENTIFY DEVICE or DCO IDENTIFY page.
func identifyWord(page []byte, word int) uint16 { return binary.LittleEndian.Uint16(page[word*2:]) }

// userSectors is the host-addressable sector count from IDENTIFY DEVICE: words 100-103 when
// 48-bit addressing is supported (word 83 bit 10), else words 60-61.
func userSectors(identify []byte) uint64 {
	if identifyWord(identify, 83)&(1<<10) != 0 {
		return binary.LittleEndian.Uint64(identify[200:208])
	}
	return uint64(binary.LittleEndian.Uint32(identify[120:124]))
}

// hpaSupported: IDENTIFY word 82 bit 10. dcoSupported: word 83 bit 11.
func hpaSupported(identify []byte) bool { return identifyWord(identify, 82)&(1<<10) != 0 }
func dcoSupported(identify []byte) bool { return identifyWord(identify, 83)&(1<<11) != 0 }

// dcoSectors is the factory maximum from DEVICE CONFIGURATION IDENTIFY: words 3-6 hold the
// maximum LBA. Word 0 must hold a revision from 1 to 3.
func dcoSectors(page []byte) (uint64, bool) {
	if revision := identifyWord(page, 0); revision == 0 || revision > 3 {
		return 0, false
	}
	return binary.LittleEndian.Uint64(page[6:14]) + 1, true
}

// lba48 assembles a 48-bit LBA from the low (7:0) and high (15:8) register bytes.
func lba48(low, mid, high, lowHigh, midHigh, highHigh byte) uint64 {
	return uint64(low) | uint64(mid)<<8 | uint64(high)<<16 | uint64(lowHigh)<<24 | uint64(midHigh)<<32 | uint64(highHigh)<<40
}

// compareHidden fills in HPA and DCO from the three counts.
func compareHidden(h HiddenAreas) HiddenAreas {
	h.HPA = h.NativeSectors > h.UserSectors
	h.DCO = h.DcoSectors > max(h.NativeSectors, h.UserSectors)
	return h
}

// SMART attributes that signal media damage, by ID.
var smartWarnings = map[byte]string{
	5:   "Reallocated sectors",
	187: "Reported uncorrectable errors",
	197: "Pending (unstable) sectors",
	198: "Offline uncorrectable sectors",
}

// ataHealth reads a SMART READ DATA page; thresholdExceeded is SMART RETURN STATUS's verdict.
func ataHealth(page []byte, thresholdExceeded bool) Health {
	status := "OK"
	var lines []string
	if thresholdExceeded {
		status = "Failing"
		lines = append(lines, "SMART status: the disk reports a failure threshold exceeded")
	} else {
		lines = append(lines, "SMART status: passed")
	}
	for i := 0; i < 30; i++ {
		entry := page[2+i*12 : 14+i*12]
		id := entry[0]
		if id == 0 {
			continue
		}
		raw := uint64(entry[5]) | uint64(entry[6])<<8 | uint64(entry[7])<<16 | uint64(entry[8])<<24 | uint64(entry[9])<<32 | uint64(entry[10])<<40
		if name, bad := smartWarnings[id]; bad {
			if raw > 0 && status == "OK" {
				status = "Warning"
			}
			lines = append(lines, fmt.Sprintf("%s: %d", name, raw))
		}
		switch id {
		case 9:
			lines = append(lines, fmt.Sprintf("Power-on hours: %d", raw&0xFFFFFFFF))
		case 194:
			lines = append(lines, fmt.Sprintf("Temperature: %d °C", raw&0xFF))
		}
	}
	return Health{status, strings.Join(lines, "\n")}
}

// nvmeHealth reads an NVMe SMART / Health Information log page (log identifier 02h).
func nvmeHealth(page []byte) Health {
	counter := func(offset int) uint64 { return binary.LittleEndian.Uint64(page[offset:]) } // low 64 bits of a 128-bit counter
	warning := page[0]
	spare, threshold, used := page[3], page[4], page[5]
	mediaErrors := counter(160)
	status := "OK"
	var lines []string
	if warning != 0 {
		status = "Failing"
		var flags []string
		for bit, name := range []string{"spare capacity below threshold", "temperature out of range", "reliability degraded", "read-only mode", "volatile backup failed", "persistent memory read-only"} {
			if warning&(1<<bit) != 0 {
				flags = append(flags, name)
			}
		}
		lines = append(lines, "Critical warning: "+strings.Join(flags, ", "))
	} else {
		lines = append(lines, "Critical warning: none")
	}
	if status == "OK" && (mediaErrors > 0 || used >= 100) {
		status = "Warning"
	}
	if spare < threshold {
		status = "Failing"
	}
	lines = append(lines,
		fmt.Sprintf("Media and data integrity errors: %d", mediaErrors),
		fmt.Sprintf("Available spare: %d%% (threshold %d%%)", spare, threshold),
		fmt.Sprintf("Percentage used: %d%%", used),
		fmt.Sprintf("Power-on hours: %d", counter(128)),
		fmt.Sprintf("Unsafe shutdowns: %d", counter(144)),
		fmt.Sprintf("Temperature: %d °C", int(binary.LittleEndian.Uint16(page[1:]))-273))
	return Health{status, strings.Join(lines, "\n")}
}
