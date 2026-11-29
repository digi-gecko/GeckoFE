package ewf

import (
	"fmt"
	"strconv"
	"strings"
	"time"
	"unicode/utf16"
	"unicode/utf8"
)

// Metadata holds case details under their EWF identifiers: c case number, n evidence
// number, a description, e examiner, t notes, md model, sn serial number, l device label,
// av acquisition software, ov acquisition operating system. Reading also returns m and u
// (acquisition and system dates as stored) and any other identifier in the image.
type Metadata map[string]string

// callerKeys are the identifiers a caller may set; the writer supplies the rest.
var callerKeys = map[string]bool{"c": true, "n": true, "a": true, "e": true, "t": true, "md": true, "sn": true, "l": true, "av": true, "ov": true}

// Category layouts written by EnCase 6. header2 lists three categories; srce and sub
// describe sources and subjects, which a physical acquisition leaves empty.
var (
	header2Keys = []string{"a", "c", "n", "e", "t", "md", "sn", "l", "av", "ov", "m", "u", "p", "pid", "dc", "ext"}
	headerKeys  = []string{"c", "n", "a", "e", "t", "av", "ov", "m", "u", "p", "r"}
)

const header2Tail = "srce\n0\t1\np\tn\tid\tev\ttb\tlo\tpo\tah\tgu\taq\n0\t0\n\t\t\t\t\t-1\t-1\t\t\t\n\n" +
	"sub\n0\t1\np\tn\tid\tnu\tco\tgu\n0\t0\n\t\t\t\t1\t\n\n"

func validateMetadata(m Metadata) error {
	total := 0
	for key, value := range m {
		if !callerKeys[key] {
			return fmt.Errorf("unsupported metadata key %q", key)
		}
		if !utf8.ValidString(value) {
			return fmt.Errorf("metadata %q is not valid UTF-8", key)
		}
		for _, r := range value {
			// Tabs and line breaks separate fields and records; values are never altered.
			if r < 0x20 || r == 0x7f || r == 0xfffe || r == 0xffff {
				return fmt.Errorf("metadata %q contains a control character; E01 headers cannot store tabs or line breaks", key)
			}
		}
		if total += len(value); total > maxMetadata/8 {
			return fmt.Errorf("metadata exceeds %d input bytes", maxMetadata/8)
		}
	}
	return nil
}

// headerSections returns the header2 (UTF-16LE, three categories) and header (ASCII,
// one category) texts, uncompressed. The ASCII header cannot hold other characters, so
// they appear there as '?'; header2 keeps the exact values and is what readers prefer.
func headerSections(m Metadata, acquired time.Time, compression uint8) (header2, header []byte) {
	values := func(keys []string, field func(string) string) string {
		out := make([]string, len(keys))
		for i, key := range keys {
			out[i] = field(key)
		}
		return strings.Join(out, "\t")
	}
	unix := strconv.FormatInt(acquired.Unix(), 10)
	text2 := "3\nmain\n" + strings.Join(header2Keys, "\t") + "\n" + values(header2Keys, func(key string) string {
		switch key {
		case "m", "u":
			return unix
		default:
			return m[key]
		}
	}) + "\n\n" + header2Tail
	header2 = []byte{0xff, 0xfe}
	for _, unit := range utf16.Encode([]rune(text2)) {
		header2 = le.AppendUint16(header2, unit)
	}

	local := acquired.Local()
	date := fmt.Sprintf("%d %d %d %d %d %d", local.Year(), local.Month(), local.Day(), local.Hour(), local.Minute(), local.Second())
	text := "1\nmain\n" + strings.Join(headerKeys, "\t") + "\n" + values(headerKeys, func(key string) string {
		switch key {
		case "m", "u":
			return date
		case "p":
			return "0"
		case "r":
			return [...]string{"n", "f", "b"}[compression]
		default:
			return asciiOnly(m[key])
		}
	}) + "\n\n"
	return header2, []byte(text)
}

func asciiOnly(s string) string {
	return strings.Map(func(r rune) rune {
		if r > 0x7e {
			return '?'
		}
		return r
	}, s)
}

// parseHeader reads the main category of a header or header2 text.
func parseHeader(p []byte) (Metadata, error) {
	text, err := headerText(p)
	if err != nil {
		return nil, err
	}
	lines := strings.Split(strings.ReplaceAll(text, "\r\n", "\n"), "\n")
	for i := 1; i+2 < len(lines); i++ {
		if lines[i] != "main" {
			continue
		}
		keys, values := strings.Split(lines[i+1], "\t"), strings.Split(lines[i+2], "\t")
		if len(keys) != len(values) {
			return nil, fmt.Errorf("metadata key/value count mismatch")
		}
		m := Metadata{}
		for j, key := range keys {
			if key != "" {
				m[key] = values[j]
			}
		}
		return m, nil
	}
	return nil, fmt.Errorf("malformed EWF header: no main category")
}

// headerText decodes UTF-16 (with a byte-order mark) or single-byte header text.
func headerText(p []byte) (string, error) {
	if len(p) >= 2 && (p[0] == 0xff && p[1] == 0xfe || p[0] == 0xfe && p[1] == 0xff) {
		if len(p)%2 != 0 {
			return "", fmt.Errorf("odd UTF-16 header length")
		}
		units := make([]uint16, 0, len(p)/2-1)
		for i := 2; i < len(p); i += 2 {
			if p[0] == 0xff {
				units = append(units, uint16(p[i])|uint16(p[i+1])<<8)
			} else {
				units = append(units, uint16(p[i])<<8|uint16(p[i+1]))
			}
		}
		for i := 0; i < len(units); i++ {
			switch {
			case utf16.IsSurrogate(rune(units[i])) && units[i] < 0xdc00:
				if i+1 == len(units) || units[i+1] < 0xdc00 || units[i+1] > 0xdfff {
					return "", fmt.Errorf("invalid UTF-16 surrogate pair")
				}
				i++
			case utf16.IsSurrogate(rune(units[i])):
				return "", fmt.Errorf("unpaired UTF-16 low surrogate")
			}
		}
		return string(utf16.Decode(units)), nil
	}
	if !utf8.Valid(p) {
		return "", fmt.Errorf("unsupported header text encoding")
	}
	return string(p), nil
}
