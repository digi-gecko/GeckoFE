package main

import (
	"os"
	"strings"
	"testing"
)

func TestRejectInvalidInputWithoutKeyOutput(t *testing.T) {
	for _, v := range []struct {
		name, input string
		args        []string
	}{
		{"missing", "", nil},
		{"malformed", "{", nil},
		{"protocol", `{"protocol":2,"op":"scan"}`, nil},
		{"operation", `{"protocol":1,"op":"unsupported"}`, nil},
		{"unapproved", `{"protocol":1,"op":"unlock","source":{"Number":1},"credential":{"type":"password","text":"synthetic-private-input"}}`, nil},
		{"command-line", "", []string{"synthetic-private-input"}},
		{"oversized", strings.Repeat("x", (2<<20)+1), nil},
	} {
		t.Run(v.name, func(t *testing.T) {
			input, err := os.CreateTemp(t.TempDir(), "request-")
			if err != nil {
				t.Fatal(err)
			}
			defer input.Close()
			if _, err := input.WriteString(v.input); err != nil {
				t.Fatal(err)
			}
			if _, err := input.Seek(0, 0); err != nil {
				t.Fatal(err)
			}
			oldArgs, oldInput := os.Args, os.Stdin
			defer func() { os.Args, os.Stdin = oldArgs, oldInput }()
			os.Args = append([]string{"geckobitlocker.exe"}, v.args...)
			os.Stdin = input
			result := run()
			if result.OK || result.Protocol != 1 || result.Error == "" || result.VMK != "" || result.FVEK != "" ||
				len(result.Recovery) != 0 || strings.Contains(result.Error, "synthetic-private-input") {
				t.Fatal("invalid request accepted, failed without explanation, or exposed sensitive input")
			}
		})
	}
}
