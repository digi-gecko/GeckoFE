package ewf

import (
	"bytes"
	"os"
	"strconv"
	"strings"
	"testing"
	"time"
)

// sections lists one segment's section types in file order, with their payloads.
func sections(t *testing.T, path string) ([]string, map[string][]byte) {
	t.Helper()
	p, err := os.ReadFile(path)
	if err != nil {
		t.Fatal(err)
	}
	var kinds []string
	payloads := map[string][]byte{}
	for at := int64(fileHeaderSize); ; {
		s, err := readDescriptor(bytes.NewReader(p), at, int64(len(p)))
		if err != nil {
			t.Fatal(err)
		}
		kinds = append(kinds, s.kind)
		payloads[s.kind] = p[s.payload : s.payload+s.length]
		if s.kind == "done" || s.kind == "next" {
			return kinds, payloads
		}
		at = s.next
	}
}

func TestEnCase6Layout(t *testing.T) {
	acquired := time.Date(2026, 7, 4, 9, 5, 7, 0, time.Local)
	m := Metadata{"c": "CASE-7", "e": "Examiner Ω", "md": "Disk Model", "sn": "SN123", "ov": "Windows PE 10.0"}
	w, r := makeImage(t, randomBytes(3*ChunkSize), Options{Metadata: m, Acquired: acquired, Compression: Best})

	kinds, payloads := sections(t, w.Paths()[0])
	got := strings.Join(kinds, ",")
	if !strings.HasPrefix(got, "header2,header2,header,volume,sectors,table,table2") || !strings.HasSuffix(got, "table2,digest,hash,done") {
		t.Fatalf("section order: %s", got)
	}
	if strings.Contains(got, "data") {
		t.Fatalf("single-segment image has a data section: %s", got)
	}

	text2, err := decompress(payloads["header2"], maxMetadata)
	if err != nil {
		t.Fatal(err)
	}
	decoded, err := headerText(text2)
	if err != nil {
		t.Fatal(err)
	}
	lines := strings.Split(decoded, "\n")
	if lines[0] != "3" || lines[1] != "main" || lines[2] != strings.Join(header2Keys, "\t") || !strings.Contains(decoded, "\nsrce\n") || !strings.Contains(decoded, "\nsub\n") {
		t.Fatalf("header2 is not the three-category layout:\n%s", decoded)
	}
	main2, err := parseHeader(text2)
	if err != nil {
		t.Fatal(err)
	}
	unix := strconv.FormatInt(acquired.Unix(), 10)
	if main2["m"] != unix || main2["u"] != unix || main2["e"] != "Examiner Ω" || main2["ov"] != "Windows PE 10.0" || main2["md"] != "Disk Model" {
		t.Fatalf("header2 values: %v", main2)
	}

	text, err := decompress(payloads["header"], maxMetadata)
	if err != nil {
		t.Fatal(err)
	}
	main, err := parseHeader(text)
	if err != nil {
		t.Fatal(err)
	}
	if !strings.HasPrefix(string(text), "1\nmain\n") || main["m"] != "2026 7 4 9 5 7" || main["e"] != "Examiner ?" || main["r"] != "b" || main["c"] != "CASE-7" {
		t.Fatalf("ASCII header: %q", text)
	}

	if r.Metadata()["e"] != "Examiner Ω" {
		t.Fatalf("reader did not prefer header2: %v", r.Metadata())
	}
	volume, err := decodeMedia(payloads["volume"])
	if err != nil {
		t.Fatal(err)
	}
	if volume.granularity != volume.sectorsPerChunk || volume.compression != 2 || volume.chunks != 3 {
		t.Fatalf("volume: %+v", volume)
	}
}

func TestContinuationSegmentsStartWithData(t *testing.T) {
	w, _ := makeImage(t, randomBytes(8*ChunkSize), Options{SegmentSize: MinimumSegmentSize, Compression: Uncompressed})
	paths := w.Paths()
	if len(paths) < 2 {
		t.Fatal("expected several segments")
	}
	for i, path := range paths {
		kinds, _ := sections(t, path)
		last := kinds[len(kinds)-1]
		switch {
		case i == 0 && (kinds[0] != "header2" || last != "next"):
			t.Fatalf("first segment: %v", kinds)
		case i > 0 && kinds[0] != "data":
			t.Fatalf("segment %d does not start with data: %v", i+1, kinds)
		case i == len(paths)-1 && last != "done":
			t.Fatalf("last segment: %v", kinds)
		}
	}
}
