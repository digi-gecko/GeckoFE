package bitlocker

import (
	"bytes"
	"context"
	"encoding/hex"
	"encoding/json"
	"errors"
	"hash/crc32"
	"io"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

type capturedSample struct {
	Offset          int64
	Length          int
	File, PlainFile string
	data            []byte
}

type capturedVolume struct {
	Schema                    int
	DisposableTestData        bool
	PartitionSize             int64
	SectorSize                int
	UsedSpaceOnly             bool
	WindowsPlaintextAvailable bool
	Samples                   []capturedSample
}

func (v capturedVolume) ReadAt(p []byte, at int64) (int, error) {
	for _, s := range v.Samples {
		if at >= s.Offset && at+int64(len(p)) <= s.Offset+int64(len(s.data)) {
			return copy(p, s.data[at-s.Offset:]), nil
		}
	}
	return 0, errors.New("fixture does not contain requested bytes; uncaptured bytes are never zero-filled")
}

func loadFixture(t *testing.T) (capturedVolume, string) {
	t.Helper()
	root := os.Getenv("GECKOFE_BITLOCKER_FIXTURE")
	if root == "" {
		t.Skip("set GECKOFE_BITLOCKER_FIXTURE to local disposable Windows-created samples for independent volume tests")
	}
	p, err := os.ReadFile(filepath.Join(root, "fixture.json"))
	if err != nil {
		t.Fatal(err)
	}
	var capture capturedVolume
	if err := json.Unmarshal(bytes.TrimPrefix(p, []byte{0xef, 0xbb, 0xbf}), &capture); err != nil {
		t.Fatal(err)
	}
	if capture.Schema != 1 || !capture.DisposableTestData {
		t.Fatal("only explicitly disposable test fixtures are accepted")
	}
	for i := range capture.Samples {
		s := &capture.Samples[i]
		if filepath.Base(s.File) != s.File || s.Offset < 0 || s.Length <= 0 {
			t.Fatal("invalid fixture index")
		}
		s.data, err = os.ReadFile(filepath.Join(root, s.File))
		if err != nil || len(s.data) != s.Length {
			t.Fatal("missing or truncated fixture sample")
		}
	}
	return capture, root
}

func TestWindowsCreatedFixture(t *testing.T) {
	capture, root := loadFixture(t)
	raw := &sectorOnlyReader{source: capture, sector: int64(capture.SectorSize)}
	partition, err := PartitionReader(raw, 0, capture.PartitionSize, capture.SectorSize)
	if err != nil {
		t.Fatal(err)
	}
	v, err := Open(partition, capture.PartitionSize)
	if err != nil {
		t.Fatal(err)
	}
	if v.UsedSpaceOnly != capture.UsedSpaceOnly {
		t.Fatal("fixture encryption mode differs from the parsed BitLocker volume")
	}
	path := os.Getenv("GECKOFE_BITLOCKER_PASSWORD_FILE")
	if path == "" {
		t.Fatal("set GECKOFE_BITLOCKER_PASSWORD_FILE to the local disposable test password; do not put it on a command line")
	}
	secret, err := os.ReadFile(path)
	if err != nil {
		t.Fatal("cannot read local test credential file")
	}
	defer clear(secret)
	// The fixture's text-file transport uses one trailing line terminator.
	// The unlock API itself never trims or normalises a password.
	password := strings.TrimSuffix(strings.TrimSuffix(string(bytes.TrimPrefix(secret, []byte{0xef, 0xbb, 0xbf})), "\n"), "\r")
	keys, err := v.Unlock(context.Background(), Credential{Type: "password", Text: password})
	password = ""
	if err != nil {
		t.Fatal(err)
	}
	defer keys.Clear()
	if len(keys.VMK) != 32 || len(keys.FVEK) == 0 {
		t.Fatal("Windows credential did not recover the complete key chain")
	}
	// Secret values are intentionally never included in test diagnostics.
	for _, c := range []Credential{
		{Type: "vmk", Text: hex.EncodeToString(keys.VMK)},
		{Type: "fvek", Text: hex.EncodeToString(keys.FVEK)},
	} {
		reopened, err := v.Unlock(context.Background(), c)
		if err != nil {
			t.Fatal("supplied raw key did not reopen the disposable volume")
		}
		reopened.Clear()
	}
	for _, recovery := range keys.Recovery {
		reopened, err := v.Unlock(context.Background(), Credential{Type: "recovery", Text: recovery})
		if err != nil || !bytes.Equal(reopened.FVEK, keys.FVEK) {
			t.Fatal("reconstructed recovery password did not authenticate the Windows volume")
		}
		reopened.Clear()
	}
	if _, err := v.Unlock(context.Background(), Credential{Type: "password", Text: "GeckoFE-deliberately-wrong-test-credential"}); err == nil {
		t.Fatal("incorrect password accepted")
	}
	reader, err := v.Reader(keys.FVEK)
	if err != nil {
		t.Fatal(err)
	}
	boot := make([]byte, v.SectorSize)
	if _, err := reader.ReadAt(boot, 0); err != nil || string(boot[3:11]) != "NTFS    " {
		t.Fatal("decrypted boot record does not identify NTFS")
	}
	// Validate the first actual NTFS MFT record, independently of the boot signature.
	mftAt := int64(little.Uint64(boot[48:])) * int64(boot[13]) * int64(v.SectorSize)
	mft := make([]byte, v.SectorSize)
	if _, err := reader.ReadAt(mft, mftAt); err == nil {
		if string(mft[:4]) != "FILE" {
			t.Fatal("decrypted MFT record signature is invalid")
		}
		t.Log("Decrypted MFT record signature verified.")
	} else {
		t.Log("MFT location is outside captured samples; MFT comparison not performed.")
	}
	compared := 0
	var comparedBytes int64
	for _, sample := range capture.Samples {
		if sample.PlainFile == "" {
			continue
		}
		if filepath.Base(sample.PlainFile) != sample.PlainFile {
			t.Fatal("invalid plaintext fixture path")
		}
		want, err := os.ReadFile(filepath.Join(root, sample.PlainFile))
		if err != nil {
			t.Fatal(err)
		}
		got := make([]byte, len(want))
		if _, err := reader.ReadAt(got, sample.Offset); err != nil {
			t.Fatal(err)
		}
		if !bytes.Equal(got, want) {
			t.Fatalf("Windows-decrypted sample differs at partition offset %d", sample.Offset)
		}
		compared++
		comparedBytes += int64(len(want))
	}
	if capture.WindowsPlaintextAvailable && compared == 0 {
		t.Fatal("fixture claimed plaintext references but supplied none")
	}
	t.Logf("Authenticated Windows-created volume: used-space-only=%t, method 0x%04x, VMK/FVEK reopening, %d reconstructed recovery credential(s), %d Windows plaintext comparisons (%d bytes, including repeated ranges).", v.UsedSpaceOnly, v.Method, len(keys.Recovery), compared, comparedBytes)
	if compared == 0 {
		t.Log("Independent full decrypted-stream equality remains UNVERIFIED: no Windows plaintext references supplied.")
	}
}

func TestRejectWindowsMetadataTampering(t *testing.T) {
	for _, test := range []struct{ name, want string }{
		{"identifier", "unsupported BitLocker identifier"},
		{"duplicate", "duplicate metadata"},
		{"state", "only fully encrypted"},
		{"crc", "CRC mismatch"},
		{"divergence", "copies disagree"},
		{"cipher", "unsupported encryption method"},
		{"reservation", "invalid metadata reservation"},
	} {
		t.Run(test.name, func(t *testing.T) {
			capture, _ := loadFixture(t)
			boot := capturedBytes(t, &capture, 0, 512)
			at := int64(little.Uint64(boot[176:]))
			header := capturedBytes(t, &capture, at, 64)
			blockSize := int(little.Uint16(header[8:])) * 16
			block := capturedBytes(t, &capture, at, blockSize+8)
			switch test.name {
			case "identifier":
				boot[160] ^= 1
			case "duplicate":
				copy(boot[184:192], boot[176:184])
			case "state":
				little.PutUint16(block[12:], 3)
			case "crc":
				block[120] ^= 1
			case "divergence":
				block[80] ^= 1
				little.PutUint32(block[blockSize+4:], crc32.ChecksumIEEE(block[:blockSize]))
			case "cipher":
				little.PutUint16(block[100:], 0x8000)
				little.PutUint32(block[blockSize+4:], crc32.ChecksumIEEE(block[:blockSize]))
			case "reservation":
				little.PutUint16(block[blockSize:], 1)
			}
			if _, err := Open(capture, capture.PartitionSize); err == nil || !strings.Contains(err.Error(), test.want) {
				t.Fatalf("tampered %s metadata was not rejected for the expected reason: %v", test.name, err)
			}
		})
	}
}

func capturedBytes(t *testing.T, c *capturedVolume, at int64, n int) []byte {
	t.Helper()
	for i := range c.Samples {
		s := &c.Samples[i]
		if at >= s.Offset && at+int64(n) <= s.Offset+int64(len(s.data)) {
			return s.data[at-s.Offset : at-s.Offset+int64(n)]
		}
	}
	t.Fatal("test modification lies outside captured samples")
	return nil
}

func TestRejectMalformedMetadata(t *testing.T) {
	for _, p := range [][]byte{nil, make([]byte, 7), make([]byte, 8), {7, 0, 0, 0, 0, 0, 1, 0}, {16, 0, 0, 0, 0, 0, 1, 0}} {
		if _, err := entries(p); len(p) > 0 && err == nil {
			t.Fatal("malformed metadata entry accepted")
		}
	}
	if _, err := Open(bytes.NewReader(make([]byte, 512)), 512); err == nil {
		t.Fatal("non-BitLocker volume accepted")
	}
	if _, err := Open(bytes.NewReader(nil), 0); err == nil {
		t.Fatal("invalid volume size accepted")
	}
	if _, err := readAt(bytes.NewReader(make([]byte, 4)), 0, 8); !errors.Is(err, io.EOF) {
		t.Fatal("truncated read did not propagate EOF")
	}
}

func TestEntriesAcceptKnownOpaqueSurfaceRecordOnly(t *testing.T) {
	record := make([]byte, 638)
	little.PutUint16(record, uint16(len(record)))
	little.PutUint16(record[2:], 0x001e)
	little.PutUint16(record[4:], 0x001d)
	little.PutUint16(record[6:], 5)

	items, err := entries(record)
	if err != nil {
		t.Fatal(err)
	}
	if len(items) != 1 || items[0].kind != 0x001e || items[0].value != 0x001d ||
		!bytes.Equal(items[0].body, record[8:]) {
		t.Fatal("opaque Surface record was not preserved")
	}

	for _, invalid := range [][]byte{
		func() []byte {
			p := append([]byte(nil), record...)
			little.PutUint16(p, 637)
			return p
		}(),
		func() []byte {
			p := append([]byte(nil), record...)
			little.PutUint16(p[2:], 0x001f)
			return p
		}(),
		func() []byte {
			p := append([]byte(nil), record...)
			little.PutUint16(p[6:], 4)
			return p
		}(),
	} {
		if _, err := entries(invalid); err == nil {
			t.Fatal("unsupported metadata entry accepted")
		}
	}
}
