package imager

import (
	"bytes"
	"context"
	"os"
	"strings"
	"testing"
)

func TestDecryptedPartitionSizeReportsAndReadback(t *testing.T) {
	// The production adapter supplies the decrypted ReaderAt. This test checks
	// acquisition semantics without depending on the metadata parser's own tests.
	for _, format := range []string{"RAW", "E01"} {
		t.Run(format, func(t *testing.T) {
			plain := sample(512 * 19)
			q := request(t, format, 512*128)
			q.BitLocker = &BitLockerSource{Offset: 512 * 4, Size: int64(len(plain)), Fingerprint: strings.Repeat("a", 64),
				FVEK: "TEST-SECRET-NEVER-IN-REPORT", Method: 0x8002}
			result, err := Run(context.Background(), q, bytes.NewReader(plain), allow,
				func(phase string, n, total int64) error {
					if total != int64(len(plain)) {
						t.Fatal("progress uses physical-disk rather than partition size")
					}
					return nil
				}, isMedia)
			if err != nil {
				t.Fatal(err)
			}
			if result.ExpectedBytes != int64(len(plain)) || result.Bytes != int64(len(plain)) ||
				result.StreamHashes != digest(plain) || !bytes.Equal(decoded(t, result, format), plain) {
				t.Fatal("decrypted partition acquisition or read-back differs")
			}
			report, err := os.ReadFile(result.ReportPath)
			if err != nil {
				t.Fatal(err)
			}
			text := string(report)
			if strings.Contains(text, q.BitLocker.FVEK) || !strings.Contains(text, "NOT an encrypted physical-disk image") ||
				!strings.Contains(text, "NOT ciphertext/source-disk hash equality") || !strings.Contains(text, "65536 bytes") {
				t.Fatal("report leaks a key or misrepresents the decrypted source")
			}
		})
	}
}

func TestDecryptedSourceInvalidRequests(t *testing.T) {
	for _, b := range []*BitLockerSource{
		{Offset: -512, Size: 512, Fingerprint: strings.Repeat("a", 64)},
		{Offset: 0, Size: 0, Fingerprint: strings.Repeat("a", 64)},
		{Offset: 512, Size: 4096, Fingerprint: strings.Repeat("a", 64)},
		{Offset: 0, Size: 512, Fingerprint: ""},
	} {
		q := request(t, "RAW", 4096)
		q.BitLocker = b
		if _, _, err := normalize(q); err == nil {
			t.Fatal("invalid decrypted source accepted")
		}
	}
	q := request(t, "RAW", 4096)
	q.BitLocker = &BitLockerSource{Offset: 0, Size: 512, Fingerprint: strings.Repeat("a", 64), FVEK: "not-hex"}
	q.ReadPolicy = "recovery"
	if _, _, err := normalize(q); err == nil {
		t.Fatal("unqualified decrypted recovery reads accepted")
	}
	q.ReadPolicy = "strict"
	if _, err := DecryptedSource(context.Background(), bytes.NewReader(make([]byte, 4096)), &q); err == nil || q.BitLocker.FVEK != "" {
		t.Fatal("invalid sector key accepted or retained in request")
	}
}
