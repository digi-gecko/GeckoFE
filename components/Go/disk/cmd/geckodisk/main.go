// geckodisk serves GeckoFE's disk access to the C# tools. It reads one JSON request per line
// on stdin and writes one JSON reply per line on stdout, until stdin closes:
//
//	{"Op":"list"}                                     -> Disks
//	{"Op":"get","Number":1}                           -> Disk
//	{"Op":"change","Disk":{...},"Offline":true,"ReadOnly":true} -> Disk (nil leaves one unchanged)
//	{"Op":"extents","Root":"D:\\"}                    -> Extents
//	{"Op":"boot-disk"}                                -> Number
//	{"Op":"assign-letters","Disk":{...}}              -> Notes (letters given despite a "no drive letter" attribute)
//	{"Op":"bitlocker","Disk":{...}}                   -> BitLocker (BitLocker and other encryption)
//	{"Op":"hidden-areas","Disk":{...}}                -> HiddenAreas (HPA/DCO; read-only ATA commands)
//	{"Op":"health","Disk":{...}}                      -> Health (SMART or the NVMe health log)
//	{"Op":"verify","Expected":[{"Disk":{...},"Access":"protected"}]} -> (nothing; Error if not as approved)
//
// Every reply has Ok, and Error when Ok is false. "geckodisk list" prints the inventory once,
// for diagnostics.
package main

import (
	"bufio"
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"path/filepath"

	"geckofe/disk"
)

// bootMediaTagFile is the tag's name at the root of the boot media; the image's own copy
// is BootMedia.id beside this program.
const bootMediaTagFile = "GeckoFE-BootMedia.id"

type request struct {
	Op       string
	Number   int
	Root     string
	Disk     *disk.Disk
	Offline  *bool
	ReadOnly *bool
	Expected []disk.Expectation
	// AllowArrivals: verify accepts newly connected disks that are offline and read-only (vendor tool sessions).
	AllowArrivals bool
}

type reply struct {
	Ok          bool
	Error       string            `json:",omitempty"`
	Disks       []disk.Disk       `json:",omitempty"`
	Disk        *disk.Disk        `json:",omitempty"`
	Extents     []int             `json:",omitempty"`
	Number      int               `json:",omitempty"`
	BitLocker   *disk.BitLocker   `json:",omitempty"`
	HiddenAreas *disk.HiddenAreas `json:",omitempty"`
	Health      *disk.Health      `json:",omitempty"`
	Notes       []string          `json:",omitempty"`
}

func main() {
	if len(os.Args) == 2 && os.Args[1] == "list" {
		disks, err := disk.List()
		if err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(1)
		}
		out := json.NewEncoder(os.Stdout)
		out.SetIndent("", "  ")
		out.Encode(disks)
		return
	}
	if err := serve(os.Stdin, os.Stdout); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}

func serve(in io.Reader, out io.Writer) error {
	lines := bufio.NewScanner(in)
	lines.Buffer(make([]byte, 64<<10), 16<<20)
	encoder := json.NewEncoder(out)
	for lines.Scan() {
		// A UTF-8 byte-order mark, as a .NET writer with the default encoding sends, is ignored.
		line := bytes.TrimPrefix(lines.Bytes(), []byte{0xEF, 0xBB, 0xBF})
		if len(bytes.TrimSpace(line)) == 0 {
			continue
		}
		var q request
		r := reply{}
		if err := json.Unmarshal(line, &q); err != nil {
			r.Error = "invalid request: " + err.Error()
		} else if err := handle(q, &r); err != nil {
			r.Error = err.Error()
		} else {
			r.Ok = true
		}
		if err := encoder.Encode(r); err != nil {
			return err
		}
	}
	return lines.Err()
}

func handle(q request, r *reply) error {
	needDisk := func() (disk.Disk, error) {
		if q.Disk == nil {
			return disk.Disk{}, fmt.Errorf("%s needs a Disk", q.Op)
		}
		return *q.Disk, nil
	}
	switch q.Op {
	case "list":
		disks, err := disk.List()
		r.Disks = disks
		return err
	case "get":
		d, err := disk.Get(q.Number)
		r.Disk = &d
		return err
	case "change":
		expected, err := needDisk()
		if err != nil {
			return err
		}
		d, err := disk.Change(expected, q.Offline, q.ReadOnly)
		r.Disk = &d
		return err
	case "extents":
		extents, err := disk.Extents(q.Root)
		r.Extents = extents
		return err
	case "boot-disk":
		number, err := disk.BootDisk(filepath.Join(disk.ExecutableDir(), "BootMedia.id"), bootMediaTagFile)
		r.Number = number
		return err
	case "assign-letters":
		expected, err := needDisk()
		if err != nil {
			return err
		}
		r.Notes, err = disk.AssignLetters(expected)
		return err
	case "bitlocker":
		expected, err := needDisk()
		if err != nil {
			return err
		}
		result := disk.ScanBitLocker(expected)
		r.BitLocker = &result
		return nil
	case "hidden-areas":
		expected, err := needDisk()
		if err != nil {
			return err
		}
		result := disk.CheckHiddenAreas(expected)
		r.HiddenAreas = &result
		return nil
	case "health":
		expected, err := needDisk()
		if err != nil {
			return err
		}
		result := disk.CheckHealth(expected)
		r.Health = &result
		return nil
	case "verify":
		current, err := disk.List()
		if err != nil {
			return err
		}
		if q.AllowArrivals {
			return disk.VerifyAllowingArrivals(current, q.Expected)
		}
		return disk.Verify(current, q.Expected)
	default:
		return errors.New("unknown operation " + q.Op)
	}
}
