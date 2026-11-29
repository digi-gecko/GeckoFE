package main

import (
	"bufio"
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"os"
	"os/signal"
	"path/filepath"
	"strings"
	"sync"
	"sync/atomic"
	"syscall"
	"time"

	imager "geckofe/imager"
)

// Process exit codes, mirrored by Disk Imager's GoAcquisition.
const (
	exitVerified      = 0
	exitFailed        = 1
	exitInterrupted   = 2
	exitRecovered     = 3
	exitSafetyStopped = 4
)

// guardTimeout bounds how long one controller safety acknowledgement may take.
const guardTimeout = 5 * time.Second

type event struct {
	Protocol int            `json:"protocol"`
	Type     string         `json:"type"`
	ID       int64          `json:"id,omitempty"`
	Phase    string         `json:"phase,omitempty"`
	Bytes    int64          `json:"bytes"`
	Total    int64          `json:"total"`
	Result   *imager.Result `json:"result,omitempty"`
	// Verification is the result of Mode "verify".
	Verification *imager.VerifyResult `json:"verification,omitempty"`
	Error        string               `json:"error,omitempty"`
}
type command struct {
	Type string `json:"type"`
	ID   int64  `json:"id"`
	OK   bool   `json:"ok"`
}

// decode parses one protocol line. A UTF-8 byte-order mark is ignored: .NET writes one to a
// child's stdin when the parent console uses a UTF-8 encoding.
var utf8BOM = []byte{0xEF, 0xBB, 0xBF}

func decode(p []byte, target any) error {
	p = bytes.TrimPrefix(p, utf8BOM)
	d := json.NewDecoder(strings.NewReader(string(p)))
	d.DisallowUnknownFields()
	if err := d.Decode(target); err != nil {
		return err
	}
	if err := d.Decode(new(any)); err != io.EOF {
		return fmt.Errorf("exactly one JSON object per line required")
	}
	return nil
}

func exitCode(err error) int {
	switch {
	case errors.Is(err, imager.ErrSafetyStop):
		return exitSafetyStopped
	case errors.Is(err, imager.ErrUserCancelled), errors.Is(err, context.Canceled):
		return exitInterrupted
	default:
		return exitFailed
	}
}

func safetyStop(format string, args ...any) error {
	return fmt.Errorf("%w: %s", imager.ErrSafetyStop, fmt.Sprintf(format, args...))
}

func run(args []string, stdin io.Reader, stdout io.Writer) int {
	if len(args) == 1 && args[0] == "--version" {
		fmt.Fprintln(stdout, "GeckoFE Imager "+imager.Version)
		return exitVerified
	}
	allowFiles := len(args) == 1 && args[0] == "--allow-file-source"
	var mu sync.Mutex
	enc := json.NewEncoder(stdout)
	emit := func(e event) error { mu.Lock(); defer mu.Unlock(); e.Protocol = 1; return enc.Encode(e) }
	fatal := func(err error) int { emit(event{Type: "error", Error: err.Error()}); return exitCode(err) }
	if len(args) > 0 && !allowFiles {
		return fatal(fmt.Errorf("usage: geckoimager.exe [--allow-file-source]; protocol JSON on stdin"))
	}
	scanner := bufio.NewScanner(stdin)
	scanner.Buffer(make([]byte, 4096), 256<<10)
	if !scanner.Scan() {
		if scanner.Err() != nil {
			return fatal(scanner.Err())
		}
		return fatal(fmt.Errorf("missing acquisition request"))
	}
	var q imager.Request
	if err := decode(scanner.Bytes(), &q); err != nil {
		return fatal(fmt.Errorf("invalid request: %w", err))
	}
	if q.Protocol != 1 {
		return fatal(fmt.Errorf("unsupported protocol"))
	}
	if q.Mode == "verify" {
		return verify(q, scanner, emit, fatal)
	}
	if q.Mode != "" {
		return fatal(fmt.Errorf("unknown mode %q", q.Mode))
	}
	if q.SourceMode != "physical" && q.SourceMode != "file-test" {
		return fatal(fmt.Errorf("sourceMode must be physical or file-test"))
	}
	if q.SourceMode == "file-test" && !allowFiles {
		return fatal(fmt.Errorf("file-test requires explicit --allow-file-source"))
	}
	ctx, cancel := context.WithCancelCause(context.Background())
	defer cancel(context.Canceled)
	// Ctrl+C and console close (SIGTERM on Windows) stop like an operator cancel,
	// so the final report is still written.
	signals := make(chan os.Signal, 1)
	signal.Notify(signals, os.Interrupt, syscall.SIGTERM)
	defer signal.Stop(signals)
	go func() {
		select {
		case <-signals:
			cancel(imager.ErrUserCancelled)
		case <-ctx.Done():
		}
	}()
	acks := make(chan command, 1)
	var pending atomic.Int64
	go func() {
		for scanner.Scan() {
			var cmd command
			if err := decode(scanner.Bytes(), &cmd); err != nil {
				cancel(safetyStop("invalid controller command: %v", err))
				return
			}
			switch cmd.Type {
			case "cancel":
				cancel(imager.ErrUserCancelled)
				return
			case "guard-result":
				if cmd.ID <= 0 || cmd.ID != pending.Load() {
					cancel(safetyStop("unexpected guard acknowledgement"))
					return
				}
				select {
				case acks <- cmd:
				case <-ctx.Done():
					return
				}
			default:
				cancel(safetyStop("unsupported controller command %q", cmd.Type))
				return
			}
		}
		if err := scanner.Err(); err != nil {
			cancel(safetyStop("controller read failed: %v", err))
		} else if q.SourceMode == "physical" {
			cancel(safetyStop("controller disconnected"))
		}
	}()
	var sequence int64
	controller := func(checkCtx context.Context) error {
		if q.SourceMode != "physical" {
			return checkCtx.Err()
		}
		if err := context.Cause(ctx); err != nil {
			return err
		}
		sequence++
		pending.Store(sequence)
		defer pending.Store(0)
		if err := emit(event{Type: "guard", ID: sequence}); err != nil {
			err = safetyStop("controller output failed: %v", err)
			cancel(err)
			return err
		}
		timer := time.NewTimer(guardTimeout)
		defer timer.Stop()
		select {
		case ack := <-acks:
			if ack.ID != sequence || !ack.OK {
				return safetyStop("controller rejected disk safety check")
			}
			return nil
		case <-checkCtx.Done():
			return context.Cause(checkCtx)
		case <-ctx.Done():
			return context.Cause(ctx)
		case <-timer.C:
			return safetyStop("controller safety acknowledgement timed out")
		}
	}
	var source *os.File
	var storage imager.Guards
	var err error
	if q.SourceMode == "physical" {
		if err := controller(ctx); err != nil {
			return fatal(err)
		}
		source, storage, err = imager.OpenPhysical(q)
		if err == nil {
			q.Checks = imager.CheckSource(q)
		}
	} else {
		if !filepath.IsAbs(q.SourcePath) || strings.HasPrefix(q.SourcePath, `\\`) || strings.HasPrefix(q.SourcePath, `//`) {
			return fatal(fmt.Errorf("file-test requires an absolute ordinary file path"))
		}
		var info os.FileInfo
		info, err = os.Lstat(q.SourcePath)
		if err == nil && !info.Mode().IsRegular() {
			err = fmt.Errorf("file-test requires a regular non-symlink file")
		}
		if err == nil {
			source, err = os.Open(q.SourcePath)
		}
		if err == nil {
			info, err = source.Stat()
			if err == nil && info.Size() != q.Source.Size {
				err = fmt.Errorf("file size differs from declared source size")
			}
		}
		noCheck := func(c context.Context) error { return c.Err() }
		storage = imager.Guards{Check: noCheck, Final: noCheck}
	}
	if err != nil {
		if source != nil {
			err = errors.Join(err, source.Close())
		}
		return fatal(err)
	}
	guards := imager.Guards{
		Check: func(c context.Context) error {
			if err := controller(c); err != nil {
				return err
			}
			return storage.Check(c)
		},
		Final: storage.Final,
	}
	last := time.Time{}
	lastPhase := ""
	progress := func(phase string, bytes, total int64) error {
		if phase == lastPhase && bytes != total && time.Since(last) < 100*time.Millisecond {
			return nil
		}
		last = time.Now()
		lastPhase = phase
		return emit(event{Type: "progress", Phase: phase, Bytes: bytes, Total: total})
	}
	var reader io.ReaderAt = source
	if q.BitLocker != nil {
		if err := guards.Check(ctx); err != nil {
			err = errors.Join(err, source.Close())
			return fatal(err)
		}
		reader, err = imager.DecryptedSource(ctx, source, &q)
		if err != nil {
			err = errors.Join(err, source.Close())
			return fatal(err)
		}
	}
	result, err := imager.Run(ctx, q, reader, guards, progress, imager.IsMediaReadError)
	err = errors.Join(err, source.Close())
	if cause := context.Cause(ctx); err != nil && cause != nil && !errors.Is(err, cause) {
		err = errors.Join(err, cause)
	}
	if err != nil {
		result.Verified, result.SourceMatched = false, false
		result.Error = err.Error()
		if result.State == "CompletedAndVerified" || result.State == "AcquiredWithReadErrors" {
			result.State = "Failed"
		}
		if emitErr := emit(event{Type: "result", Result: &result, Error: err.Error()}); emitErr != nil {
			return exitFailed
		}
		return exitCode(err)
	}
	if err := emit(event{Type: "result", Result: &result}); err != nil {
		return exitFailed
	}
	if len(result.Recovery) > 0 {
		return exitRecovered
	}
	return exitVerified
}

// verify checks an existing image. Progress events use the phase "Verifying"; the result
// event carries "verification". Exit code 0 when every recorded hash matched, 1 otherwise,
// 2 when cancelled (a "cancel" command on stdin, or Ctrl+C).
func verify(q imager.Request, scanner *bufio.Scanner, emit func(event) error, fatal func(error) int) int {
	ctx, cancel := context.WithCancelCause(context.Background())
	defer cancel(context.Canceled)
	signals := make(chan os.Signal, 1)
	signal.Notify(signals, os.Interrupt, syscall.SIGTERM)
	defer signal.Stop(signals)
	go func() {
		select {
		case <-signals:
			cancel(imager.ErrUserCancelled)
		case <-ctx.Done():
		}
	}()
	go func() {
		for scanner.Scan() {
			var cmd command
			if decode(scanner.Bytes(), &cmd) == nil && cmd.Type == "cancel" {
				cancel(imager.ErrUserCancelled)
				return
			}
		}
	}()
	last := time.Time{}
	result, err := imager.VerifyImage(ctx, q.ImagePath, func(done, total int64) error {
		if err := context.Cause(ctx); err != nil {
			return err
		}
		if done != total && time.Since(last) < 100*time.Millisecond {
			return nil
		}
		last = time.Now()
		return emit(event{Type: "progress", Phase: "Verifying", Bytes: done, Total: total})
	})
	if err != nil {
		if cause := context.Cause(ctx); cause != nil && !errors.Is(err, cause) {
			err = errors.Join(err, cause)
		}
		return fatal(err)
	}
	if err := emit(event{Type: "result", Verification: &result}); err != nil {
		return exitFailed
	}
	if !result.Verified {
		return exitFailed
	}
	return exitVerified
}

func main() { os.Exit(run(os.Args[1:], os.Stdin, os.Stdout)) }
