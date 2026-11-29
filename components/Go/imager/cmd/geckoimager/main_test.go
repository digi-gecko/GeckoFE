package main

import (
	"bytes"
	"encoding/json"
	"io"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	imager "geckofe/imager"
)

func fixture(t *testing.T) imager.Request {
	t.Helper()
	p := filepath.Join(t.TempDir(), "source.bin")
	if e := os.WriteFile(p, bytes.Repeat([]byte{0x42}, 4096), 0600); e != nil {
		t.Fatal(e)
	}
	return imager.Request{Protocol: 1, SourceMode: "file-test", SourcePath: p,
		Source: imager.Device{Size: 4096, SectorSize: 512}, OutputRoot: t.TempDir(), ImageName: "disk",
		Format: "RAW", SessionID: "synthetic", CaseNumber: "case", EvidenceNumber: "evidence",
		UniqueDescription: "Synthetic source", Examiner: "tester"}
}
func TestFileProtocol(t *testing.T) {
	for _, format := range []string{"RAW", "E01"} {
		t.Run(format, func(t *testing.T) {
			q := fixture(t)
			q.Format = format
			in, _ := json.Marshal(q)
			var out bytes.Buffer
			if code := run([]string{"--allow-file-source"}, bytes.NewReader(append(in, '\n')), &out); code != 0 {
				t.Fatalf("code=%d %s", code, out.String())
			}
			dec := json.NewDecoder(&out)
			count := 0
			terminal := false
			for dec.More() {
				var e event
				if err := dec.Decode(&e); err != nil {
					t.Fatal(err)
				}
				if e.Protocol != 1 {
					t.Fatal(e)
				}
				switch e.Type {
				case "progress":
					count++
				case "result":
					terminal = true
					if e.Result == nil || !e.Result.Verified || e.Result.State != "CompletedAndVerified" {
						t.Fatalf("%+v", e)
					}
				default:
					t.Fatal(e)
				}
			}
			if !terminal || count < 3 {
				t.Fatal(terminal, count)
			}
		})
	}
}
func TestRequestWithByteOrderMark(t *testing.T) {
	q := fixture(t)
	in, _ := json.Marshal(q)
	var out bytes.Buffer
	if code := run([]string{"--allow-file-source"}, bytes.NewReader(append(append(utf8BOM, in...), '\n')), &out); code != exitVerified {
		t.Fatalf("code=%d %s", code, out.String())
	}
}

func TestBadRequests(t *testing.T) {
	q := fixture(t)
	p, _ := json.Marshal(q)
	for _, input := range []string{"", `{}`, `{"protocol":99}`, `{"protocol":1,"unknown":true}`, string(p) + ` {}`, strings.Repeat("x", 257<<10)} {
		var out bytes.Buffer
		if code := run([]string{"--allow-file-source"}, strings.NewReader(input+"\n"), &out); code != 1 {
			t.Fatal(code, input)
		}
		if !strings.Contains(out.String(), `"type":"error"`) {
			t.Fatal(out.String())
		}
	}
	var out bytes.Buffer
	if code := run(nil, bytes.NewReader(p), &out); code != 1 || !strings.Contains(out.String(), "requires explicit") {
		t.Fatal(code, out.String())
	}
}
func TestPhysicalControllerFailClosed(t *testing.T) {
	for mode, want := range map[string]int{"disconnect": exitSafetyStopped, "reject": exitSafetyStopped, "bad-id": exitSafetyStopped, "cancel": exitInterrupted, "timeout": exitSafetyStopped} {
		t.Run(mode, func(t *testing.T) {
			q := fixture(t)
			q.SourceMode = "physical"
			inputR, inputW := io.Pipe()
			outputR, outputW := io.Pipe()
			done := make(chan int, 1)
			go func() { done <- run(nil, inputR, outputW); outputW.Close() }()
			enc := json.NewEncoder(inputW)
			if err := enc.Encode(q); err != nil {
				t.Fatal(err)
			}
			dec := json.NewDecoder(outputR)
			var first event
			if e := dec.Decode(&first); e != nil {
				t.Fatal(e)
			}
			if first.Type != "guard" || first.ID != 1 {
				t.Fatal(first)
			}
			switch mode {
			case "disconnect":
				inputW.Close()
			case "reject":
				enc.Encode(command{Type: "guard-result", ID: 1, OK: false})
			case "bad-id":
				enc.Encode(command{Type: "guard-result", ID: 2, OK: true})
			case "cancel":
				enc.Encode(command{Type: "cancel"})
			}
			var terminal event
			if e := dec.Decode(&terminal); e != nil {
				t.Fatal(e)
			}
			if terminal.Type != "error" || terminal.Error == "" {
				t.Fatal(terminal)
			}
			select {
			case code := <-done:
				if code != want {
					t.Fatalf("exit code %d, want %d", code, want)
				}
			case <-time.After(10 * time.Second):
				t.Fatal("controller failure hung")
			}
			inputW.Close()
			inputR.Close()
			outputR.Close()
		})
	}
}
