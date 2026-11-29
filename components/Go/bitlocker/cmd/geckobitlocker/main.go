package main

import (
	"bufio"
	"context"
	"encoding/hex"
	"encoding/json"
	"fmt"
	"os"
	"time"

	"geckofe/bitlocker"
	"geckofe/disk"
)

type request struct {
	Protocol    int                  `json:"protocol"`
	Op          string               `json:"op"`
	Source      disk.Disk            `json:"source"`
	Inventory   []disk.Expectation   `json:"inventory"`
	BootDisk    int                  `json:"bootDisk"`
	Partition   int                  `json:"partition"`
	Fingerprint string               `json:"fingerprint"`
	Credential  bitlocker.Credential `json:"credential"`
}
type reply struct {
	Protocol   int                   `json:"protocol"`
	OK         bool                  `json:"ok"`
	Error      string                `json:"error,omitempty"`
	Partitions []bitlocker.Partition `json:"partitions,omitempty"`
	VMK        string                `json:"vmk,omitempty"`
	FVEK       string                `json:"fvek,omitempty"`
	Recovery   []string              `json:"recovery,omitempty"`
}

func run() (result reply) {
	result.Protocol = 1
	if len(os.Args) == 2 && os.Args[1] == "--version" {
		fmt.Println("GeckoFE BitLocker backend 0.1.0")
		return reply{OK: true}
	}
	if len(os.Args) != 1 {
		result.Error = "geckobitlocker accepts one JSON request on stdin, not command-line credentials"
		return
	}
	scan := bufio.NewScanner(os.Stdin)
	scan.Buffer(make([]byte, 4096), 2<<20)
	if !scan.Scan() {
		result.Error = "missing or oversized request"
		return
	}
	var q request
	if err := json.Unmarshal(scan.Bytes(), &q); err != nil || q.Protocol != 1 {
		result.Error = "invalid BitLocker request"
		return
	}
	defer clear(q.Credential.BEK)
	defer func() { q.Credential.Text = "" }()
	if q.Op != "scan" && q.Op != "unlock" {
		result.Error = "unknown BitLocker operation"
		return
	}
	ctx, cancel := context.WithTimeout(context.Background(), 2*time.Minute)
	defer cancel()
	f, guard, err := bitlocker.OpenPhysical(q.Source, q.Inventory, q.BootDisk)
	if err != nil {
		result.Error = err.Error()
		return
	}
	defer func() {
		if err := f.Close(); err != nil {
			result.OK = false
			result.Error = "source close failed"
			result.VMK = ""
			result.FVEK = ""
			result.Recovery = nil
		}
	}()
	partitions, err := bitlocker.Partitions(f, q.Source.Size)
	if err != nil {
		result.Error = err.Error()
		return
	}
	for _, p := range partitions {
		if q.Op == "unlock" && p.Number != q.Partition {
			continue
		}
		section, err := bitlocker.PartitionReader(f, p.Offset, p.Size, q.Source.SectorSize)
		if err != nil {
			result.Error = err.Error()
			return
		}
		boot := make([]byte, 512)
		if _, err := section.ReadAt(boot, 0); err != nil {
			result.Error = "partition header read failed"
			return
		}
		if string(boot[3:11]) != "-FVE-FS-" {
			continue
		}
		v, err := bitlocker.Open(section, p.Size)
		if err != nil {
			p.Error = err.Error()
			result.Partitions = append(result.Partitions, p)
			if q.Op == "unlock" {
				result.Error = err.Error()
				return
			}
			continue
		}
		p.Info = v
		result.Partitions = append(result.Partitions, p)
		if q.Op == "unlock" {
			if q.Fingerprint == "" || q.Fingerprint != v.Fingerprint {
				result.Error = "volume metadata changed; scan and unlock again"
				return
			}
			k, err := v.Unlock(ctx, q.Credential)
			if err != nil {
				result.Error = err.Error()
				return
			}
			defer k.Clear()
			if err := guard(ctx); err != nil {
				result.Error = err.Error()
				return
			}
			result.VMK = hex.EncodeToString(k.VMK)
			result.FVEK = hex.EncodeToString(k.FVEK)
			result.Recovery = append([]string(nil), k.Recovery...)
		}
	}
	if q.Op == "unlock" && result.FVEK == "" {
		result.Error = "selected BitLocker partition was not found"
		return
	}
	if err := guard(ctx); err != nil {
		result.Error = err.Error()
		result.VMK = ""
		result.FVEK = ""
		result.Recovery = nil
		return
	}
	result.OK = true
	return
}

func main() {
	result := run()
	if result.Protocol == 0 {
		return
	}
	if err := json.NewEncoder(os.Stdout).Encode(result); err != nil {
		os.Exit(1)
	}
	if !result.OK {
		os.Exit(1)
	}
}
