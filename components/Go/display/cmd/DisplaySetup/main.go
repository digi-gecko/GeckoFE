//go:build windows

// DisplaySetup applies the GeckoFE display policy before any window opens (Startup.cmd
// runs it first): switch to 1920 wide at the native aspect ratio if the driver offers it,
// then set the system DPI for the resulting resolution. Options, used by the desktop's
// display settings:
//
//	/mode WxH   use this mode instead of the policy's choice
//	/dpi N      use N percent instead of the policy's DPI
//	/dpi-only   keep the current mode; re-apply the DPI (after a display change)
//	/list       print the current mode, offered sizes, DPI steps and last state as JSON
//
// Exit codes: 0 applied, 1 the DPI could not be applied, 2 invalid arguments or no display.
// /report-dpi exits with this process's system DPI (used to verify a change).
package main

import (
	"encoding/json"
	"fmt"
	"os"
	"strconv"
	"strings"

	"geckofe/display"
)

var log = display.Logger("Display")

func main() {
	display.MakeDPIAware()
	if len(os.Args) == 2 && os.Args[1] == "/report-dpi" {
		os.Exit(display.CurrentDPI())
	}
	if len(os.Args) == 2 && os.Args[1] == "/list" {
		if err := list(); err != nil {
			fmt.Fprintln(os.Stderr, err)
			os.Exit(2)
		}
		return
	}
	code, err := run(os.Args[1:])
	if err != nil {
		// Any failure is logged: a silent failure here leaves every window unscaled.
		log("Display setup failed: " + err.Error())
	}
	os.Exit(code)
}

func list() error {
	current, err := display.Current()
	if err != nil {
		return err
	}
	state, _ := display.LoadState()
	return json.NewEncoder(os.Stdout).Encode(struct {
		Current    string
		Sizes      []string
		DpiSteps   []int
		DpiPercent int
		DpiApplied bool
	}{current.String(), display.Sizes(display.Available()), display.DPISteps(), state.DpiPercent, state.DpiApplied})
}

func run(args []string) (int, error) {
	var requested *display.Mode
	requestedDPI := 0
	keepMode := false
	for i := 0; i < len(args); i++ {
		switch {
		case args[i] == "/mode" && i+1 < len(args):
			i++
			m, err := offeredMode(args[i])
			if err != nil {
				return 2, err
			}
			requested = &m
		case args[i] == "/dpi" && i+1 < len(args):
			i++
			percent, err := strconv.Atoi(args[i])
			if err != nil {
				return 2, fmt.Errorf("invalid DPI %q", args[i])
			}
			requestedDPI = percent
		case args[i] == "/dpi-only":
			keepMode = true
		default:
			return 2, fmt.Errorf("unknown argument: %s", args[i])
		}
	}

	native, err := display.Current()
	if err != nil {
		return 2, err
	}
	available := display.Available()
	state := display.State{Mode: native.String()}
	log("Current display mode: " + native.String())
	log("Modes offered: " + strings.Join(display.Sizes(available), ", "))
	target, change := display.Mode{}, false
	switch {
	case requested != nil:
		target, change = *requested, true
	case !keepMode:
		target, change = display.ChooseMode(native, available)
	}
	if change && target != native {
		result := display.Apply(target)
		applied, readErr := display.Current()
		state.ModeChanged = result == 0 && readErr == nil && applied.Width == target.Width && applied.Height == target.Height
		if state.ModeChanged {
			log("Display mode changed to " + applied.String() + ".")
			state.Mode = applied.String()
		} else {
			log(fmt.Sprintf("Display mode change to %s was not applied (result %d); keeping %s and scaling instead.", target, result, native))
		}
	} else if !keepMode {
		log(fmt.Sprintf("No %d-wide mode at the native aspect ratio is needed or offered; keeping %s.", display.TargetWidth, native))
	}

	final, err := display.Current()
	if err != nil {
		final = native
	}
	state.DpiPercent = requestedDPI
	if state.DpiPercent == 0 {
		state.DpiPercent = display.ChooseDPIPercent(final.Width, final.Height)
	}
	state.DpiMethod = display.ApplyDPI(state.DpiPercent, log)
	state.DpiApplied = state.DpiMethod != ""
	if state.DpiApplied {
		state.Message = fmt.Sprintf("Display %s at %d%% (%s).", state.Mode, state.DpiPercent, state.DpiMethod)
	} else {
		seen, _ := display.NewProcessPercent()
		state.Message = fmt.Sprintf("Display %s: %d%% DPI could not be applied; programs will use %d%%.", state.Mode, state.DpiPercent, seen)
	}
	log(state.Message)
	if err := state.Save(); err != nil {
		log("The display state could not be saved: " + err.Error())
	}
	if !state.DpiApplied {
		return 1, nil
	}
	return 0, nil
}

// offeredMode finds the highest-refresh 24-bit or deeper mode of a "WIDTHxHEIGHT" size.
func offeredMode(size string) (display.Mode, error) {
	var width, height int
	if _, err := fmt.Sscanf(size, "%dx%d", &width, &height); err != nil {
		return display.Mode{}, fmt.Errorf("use /mode WIDTHxHEIGHT")
	}
	var best display.Mode
	for _, m := range display.Available() {
		if m.Width == width && m.Height == height && m.BitsPerPixel >= 24 && m.Frequency > best.Frequency {
			best = m
		}
	}
	if best.Width == 0 {
		return display.Mode{}, fmt.Errorf("the display does not offer %s", size)
	}
	return best, nil
}
