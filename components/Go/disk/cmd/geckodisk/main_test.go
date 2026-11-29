package main

import (
	"bytes"
	"encoding/json"
	"strings"
	"testing"
)

func TestServeProtocol(t *testing.T) {
	in := "\xEF\xBB\xBF{\"Op\":\"nonsense\"}\n\nnot json\n{\"Op\":\"change\"}\n" +
		`{"Op":"verify","Expected":[{"Disk":{"Number":0,"Identity":"x","Size":512,"SectorSize":512},"Access":"any"}]}` + "\n"
	var out bytes.Buffer
	if err := serve(strings.NewReader(in), &out); err != nil {
		t.Fatal(err)
	}
	var replies []reply
	for _, line := range strings.Split(strings.TrimSpace(out.String()), "\n") {
		var r reply
		if err := json.Unmarshal([]byte(line), &r); err != nil {
			t.Fatal(err)
		}
		replies = append(replies, r)
	}
	if len(replies) != 4 {
		t.Fatalf("%d replies for 4 requests:\n%s", len(replies), out.String())
	}
	for i, want := range []string{"unknown operation", "invalid request", "needs a Disk", ""} {
		if replies[i].Ok || !strings.Contains(replies[i].Error, want) {
			t.Fatalf("reply %d: %+v, want an error containing %q", i, replies[i], want)
		}
	}
}
