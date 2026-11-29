//go:build windows

package display

import (
	"context"
	"encoding/binary"
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"slices"
	"syscall"
	"time"
	"unsafe"
)

var (
	user32   = syscall.NewLazyDLL("user32.dll")
	gdi32    = syscall.NewLazyDLL("gdi32.dll")
	advapi32 = syscall.NewLazyDLL("advapi32.dll")

	enumDisplaySettings     = user32.NewProc("EnumDisplaySettingsW")
	changeDisplaySettingsEx = user32.NewProc("ChangeDisplaySettingsExW")
	setProcessDPIAware      = user32.NewProc("SetProcessDPIAware")
	systemParametersInfo    = user32.NewProc("SystemParametersInfoW")
	getDC                   = user32.NewProc("GetDC")
	releaseDC               = user32.NewProc("ReleaseDC")
	getBufferSizes          = user32.NewProc("GetDisplayConfigBufferSizes")
	queryDisplayConfig      = user32.NewProc("QueryDisplayConfig")
	getDeviceInfo           = user32.NewProc("DisplayConfigGetDeviceInfo")
	setDeviceInfo           = user32.NewProc("DisplayConfigSetDeviceInfo")
	getDeviceCaps           = gdi32.NewProc("GetDeviceCaps")
	regCreateKeyEx          = advapi32.NewProc("RegCreateKeyExW")
	regSetValueEx           = advapi32.NewProc("RegSetValueExW")
)

const (
	enumCurrentSettings = 0xFFFFFFFF
	dmBitsPerPel        = 0x40000
	dmPelsWidth         = 0x80000
	dmPelsHeight        = 0x100000
	dmDisplayFrequency  = 0x400000
	cdsTest             = 0x2
	logPixelsX          = 88

	spiGetLogicalDPIOverride = 0x009E
	spiSetLogicalDPIOverride = 0x009F
	spifUpdateIniFile        = 0x1

	qdcOnlyActivePaths = 0x2
	pathInfoSize       = 72
	modeInfoSize       = 64
	getDPIScale        = -3
	setDPIScale        = -4
)

// steps are the scales Windows supports; relative DPI values index this table.
var steps = []int{100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500}

// devMode is DEVMODEW with the display fields (220 bytes).
type devMode struct {
	deviceName         [32]uint16
	specVersion        uint16
	driverVersion      uint16
	size               uint16
	driverExtra        uint16
	fields             uint32
	positionX          int32
	positionY          int32
	displayOrientation uint32
	displayFixedOutput uint32
	color              int16
	duplex             int16
	yResolution        int16
	ttOption           int16
	collate            int16
	formName           [32]uint16
	logPixels          uint16
	bitsPerPel         uint32
	pelsWidth          uint32
	pelsHeight         uint32
	displayFlags       uint32
	displayFrequency   uint32
	icmMethod          uint32
	icmIntent          uint32
	mediaType          uint32
	ditherType         uint32
	reserved1          uint32
	reserved2          uint32
	panningWidth       uint32
	panningHeight      uint32
}

func newDevMode() *devMode {
	m := &devMode{}
	m.size = uint16(unsafe.Sizeof(*m))
	return m
}

func (m *devMode) mode() Mode {
	return Mode{int(m.pelsWidth), int(m.pelsHeight), int(m.bitsPerPel), int(m.displayFrequency)}
}

// MakeDPIAware makes this process system-DPI aware, so it sees real pixels and the real DPI.
func MakeDPIAware() { setProcessDPIAware.Call() }

// Current is the primary display's mode.
func Current() (Mode, error) {
	m := newDevMode()
	if ok, _, err := enumDisplaySettings.Call(0, enumCurrentSettings, uintptr(unsafe.Pointer(m))); ok == 0 {
		return Mode{}, fmt.Errorf("the current display mode could not be read: %w", err)
	}
	return m.mode(), nil
}

// Available lists every mode the primary display driver offers, without duplicates.
func Available() []Mode {
	var modes []Mode
	for index := uintptr(0); ; index++ {
		m := newDevMode()
		if ok, _, _ := enumDisplaySettings.Call(0, index, uintptr(unsafe.Pointer(m))); ok == 0 {
			return modes
		}
		if mode := m.mode(); !slices.Contains(modes, mode) {
			modes = append(modes, mode)
		}
	}
}

// Apply tests, then applies, a mode for this session. It returns the DISP_CHANGE result.
func Apply(target Mode) int32 {
	m := newDevMode()
	m.pelsWidth, m.pelsHeight = uint32(target.Width), uint32(target.Height)
	m.bitsPerPel, m.displayFrequency = uint32(target.BitsPerPixel), uint32(target.Frequency)
	m.fields = dmPelsWidth | dmPelsHeight | dmBitsPerPel | dmDisplayFrequency
	change := func(flags uintptr) int32 {
		result, _, _ := changeDisplaySettingsEx.Call(0, uintptr(unsafe.Pointer(m)), 0, flags, 0)
		return int32(result)
	}
	if result := change(cdsTest); result != 0 {
		return result
	}
	return change(0)
}

// CurrentDPI is this process's system DPI, in dots per inch.
func CurrentDPI() int {
	dc, _, _ := getDC.Call(0)
	defer releaseDC.Call(0, dc)
	dpi, _, _ := getDeviceCaps.Call(dc, logPixelsX)
	return int(dpi)
}

// NewProcessPercent is the system DPI a newly started process sees, in percent. It runs
// this program again with /report-dpi, which exits with its DPI.
func NewProcessPercent() (int, error) {
	self, err := os.Executable()
	if err != nil {
		return 0, err
	}
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	err = exec.CommandContext(ctx, self, "/report-dpi").Run()
	var exit *exec.ExitError
	if err != nil && !errors.As(err, &exit) {
		return 0, fmt.Errorf("the DPI verification process failed: %w", err)
	}
	if exit == nil {
		return 0, fmt.Errorf("the DPI verification process reported no DPI")
	}
	return exit.ExitCode() * 100 / 96, nil
}

// ApplyDPI sets the session's system DPI and returns the method that took effect, or "".
// Windows PE has no DWM, so the APIs behave differently from full Windows; each method is
// tried in turn, every outcome is logged, and a new process confirms the result.
func ApplyDPI(percent int, log func(string)) string {
	if !slices.Contains(steps, percent) {
		log(fmt.Sprintf("Unsupported DPI step: %d%%.", percent))
		return ""
	}
	log(fmt.Sprintf("System DPI before change: %d dpi; target %d%%.", CurrentDPI(), percent))
	if err := writeUserSettings(percent); err != nil {
		log("Per-user DPI settings could not be written: " + err.Error())
	}
	for _, method := range []struct {
		name  string
		apply func(int, func(string)) error
	}{{"logical DPI override", applyLogicalOverride}, {"display configuration", applyDisplayConfig}} {
		if err := method.apply(percent, log); err != nil {
			log(fmt.Sprintf("DPI method '%s' failed: %v", method.name, err))
			continue
		}
		seen, err := NewProcessPercent()
		if err != nil {
			log("DPI verification failed: " + err.Error())
			continue
		}
		log(fmt.Sprintf("DPI method '%s' applied; a newly started process sees %d%%.", method.name, seen))
		if seen == percent {
			return method.name
		}
	}
	if seen, err := NewProcessPercent(); err == nil && seen == percent {
		return "user settings"
	}
	return ""
}

const (
	regSz    = 1
	regDword = 4
)

// setDesktopValues writes values under HKCU\Control Panel\Desktop; each value is a uint32
// (REG_DWORD) or a string (REG_SZ).
func setDesktopValues(values map[string]any) error {
	const hkeyCurrentUser, keySetValue = 0x80000001, 0x0002
	path, _ := syscall.UTF16PtrFromString(`Control Panel\Desktop`)
	var key syscall.Handle
	if status, _, _ := regCreateKeyEx.Call(hkeyCurrentUser, uintptr(unsafe.Pointer(path)), 0, 0, 0, keySetValue, 0, uintptr(unsafe.Pointer(&key)), 0); status != 0 {
		return syscall.Errno(status)
	}
	defer syscall.RegCloseKey(key)
	for name, value := range values {
		var kind uint32
		var data []byte
		switch v := value.(type) {
		case uint32:
			kind, data = regDword, binary.LittleEndian.AppendUint32(nil, v)
		case string:
			text, _ := syscall.UTF16FromString(v)
			kind = regSz
			for _, unit := range text {
				data = binary.LittleEndian.AppendUint16(data, unit)
			}
		}
		n, _ := syscall.UTF16PtrFromString(name)
		if status, _, _ := regSetValueEx.Call(uintptr(key), uintptr(unsafe.Pointer(n)), 0, uintptr(kind), uintptr(unsafe.Pointer(&data[0])), uintptr(len(data))); status != 0 {
			return fmt.Errorf("%s: %w", name, syscall.Errno(status))
		}
	}
	return nil
}

// writeUserSettings stores the per-user DPI a new session reads; harmless when a runtime method applies.
func writeUserSettings(percent int) error {
	return setDesktopValues(map[string]any{"LogPixels": uint32(96 * percent / 100), "Win8DpiScaling": uint32(1)})
}

func stepName(index int) string {
	if index >= 0 && index < len(steps) {
		return fmt.Sprintf("%d%%", steps[index])
	}
	return fmt.Sprintf("step %d", index)
}

// applyLogicalOverride sets the single-display DPI override, relative to the recommended DPI.
// SPI_GETLOGICALDPIOVERRIDE reports the lowest relative value allowed (100% relative to the
// recommended scale), not the current one, so the recommended step is its magnitude.
func applyLogicalOverride(percent int, log func(string)) error {
	var minimum int32
	if ok, _, err := systemParametersInfo.Call(spiGetLogicalDPIOverride, 0, uintptr(unsafe.Pointer(&minimum)), 0); ok == 0 {
		return fmt.Errorf("SPI_GETLOGICALDPIOVERRIDE: %w", err)
	}
	recommended := abs(int(minimum))
	target := slices.Index(steps, percent) - recommended
	log(fmt.Sprintf("Logical DPI override: current %d dpi, relative minimum %d (recommended %s); applying relative %d.", CurrentDPI(), minimum, stepName(recommended), target))
	if ok, _, err := systemParametersInfo.Call(spiSetLogicalDPIOverride, uintptr(int32(target)), 0, spifUpdateIniFile); ok == 0 {
		return fmt.Errorf("SPI_SETLOGICALDPIOVERRIDE: %w", err)
	}
	return nil
}

// deviceInfoHeader is DISPLAYCONFIG_DEVICE_INFO_HEADER: type, size, adapter LUID, source id.
func deviceInfoHeader(kind int32, size int, adapter uint64, source uint32) []byte {
	p := make([]byte, size)
	binary.LittleEndian.PutUint32(p[0:], uint32(kind))
	binary.LittleEndian.PutUint32(p[4:], uint32(size))
	binary.LittleEndian.PutUint64(p[8:], adapter)
	binary.LittleEndian.PutUint32(p[16:], source)
	return p
}

func win32(result uintptr, call string) error {
	if result != 0 {
		return fmt.Errorf("%s: %w", call, syscall.Errno(result))
	}
	return nil
}

// applyDisplayConfig sets the scale of every active display source, relative to its recommended scale.
func applyDisplayConfig(percent int, log func(string)) error {
	var paths, modes uint32
	if err := win32(callResult(getBufferSizes.Call(qdcOnlyActivePaths, uintptr(unsafe.Pointer(&paths)), uintptr(unsafe.Pointer(&modes)))), "GetDisplayConfigBufferSizes"); err != nil {
		return err
	}
	pathInfo := make([]byte, max(1, paths)*pathInfoSize)
	modeInfo := make([]byte, max(1, modes)*modeInfoSize)
	if err := win32(callResult(queryDisplayConfig.Call(qdcOnlyActivePaths, uintptr(unsafe.Pointer(&paths)), uintptr(unsafe.Pointer(&pathInfo[0])),
		uintptr(unsafe.Pointer(&modes)), uintptr(unsafe.Pointer(&modeInfo[0])), 0)), "QueryDisplayConfig"); err != nil {
		return err
	}
	if paths == 0 {
		return fmt.Errorf("no active display paths")
	}
	for i := 0; i < int(paths); i++ {
		// DISPLAYCONFIG_PATH_SOURCE_INFO opens the path: adapter LUID, then source id.
		adapter := binary.LittleEndian.Uint64(pathInfo[i*pathInfoSize:])
		source := binary.LittleEndian.Uint32(pathInfo[i*pathInfoSize+8:])
		query := deviceInfoHeader(getDPIScale, 32, adapter, source)
		if err := win32(callResult(getDeviceInfo.Call(uintptr(unsafe.Pointer(&query[0])))), "DisplayConfigGetDeviceInfo"); err != nil {
			return err
		}
		minimum := int(int32(binary.LittleEndian.Uint32(query[20:])))
		current := int(int32(binary.LittleEndian.Uint32(query[24:])))
		maximum := int(int32(binary.LittleEndian.Uint32(query[28:])))
		recommended := abs(minimum)
		relative := max(minimum, min(maximum, slices.Index(steps, percent)-recommended))
		log(fmt.Sprintf("Display source %d: relative scale minimum %d, current %d, maximum %d (recommended %s, current %s); applying %s.",
			source, minimum, current, maximum, stepName(recommended), stepName(recommended+current), stepName(recommended+relative)))
		set := deviceInfoHeader(setDPIScale, 24, adapter, source)
		binary.LittleEndian.PutUint32(set[20:], uint32(int32(relative)))
		if err := win32(callResult(setDeviceInfo.Call(uintptr(unsafe.Pointer(&set[0])))), "DisplayConfigSetDeviceInfo"); err != nil {
			return err
		}
	}
	return nil
}

func callResult(result, _ uintptr, _ error) uintptr { return result }

// State is what DisplaySetup applied, read by the GeckoFE programs; field names are its JSON form.
type State struct {
	Mode        string
	ModeChanged bool
	DpiPercent  int
	DpiApplied  bool
	DpiMethod   string
	Message     string
}

func windowsTemp() string {
	root := os.Getenv("SystemRoot")
	if root == "" {
		root = `X:\Windows`
	}
	return filepath.Join(root, "Temp")
}

// StatePath is where the state is written (X:\Windows\Temp\GeckoFE-Display.json).
func StatePath() string { return filepath.Join(windowsTemp(), "GeckoFE-Display.json") }

func (s State) Save() error {
	p, err := json.Marshal(s)
	if err != nil {
		return err
	}
	return os.WriteFile(StatePath(), p, 0o644)
}

// LoadState reads the last saved state, if any.
func LoadState() (State, bool) {
	var s State
	p, err := os.ReadFile(StatePath())
	return s, err == nil && json.Unmarshal(p, &s) == nil
}

// Logger appends to the GeckoFE session log in the format every GeckoFE program uses.
func Logger(source string) func(string) {
	path := filepath.Join(windowsTemp(), "GeckoFE.log")
	return func(message string) {
		line := time.Now().Format("2006-01-02 15:04:05") + " [" + source + "] " + message + "\r\n"
		if f, err := os.OpenFile(path, os.O_CREATE|os.O_APPEND|os.O_WRONLY, 0o644); err == nil {
			f.WriteString(line)
			f.Close()
		}
	}
}
