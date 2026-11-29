//go:build !windows

package disk

import "errors"

var errWindowsOnly = errors.New("disk access requires Windows")

func IsWindowsPE() bool                       { return false }
func Get(int) (Disk, error)                   { return Disk{}, errWindowsOnly }
func List() ([]Disk, error)                   { return nil, errWindowsOnly }
func Change(Disk, *bool, *bool) (Disk, error) { return Disk{}, errWindowsOnly }
func Extents(string) ([]int, error)           { return nil, errWindowsOnly }
func AssignLetters(Disk) ([]string, error)    { return nil, errWindowsOnly }
func BootDisk(string, string) (int, error)    { return -1, errWindowsOnly }
func ScanBitLocker(Disk) BitLocker            { return BitLocker{"Unknown", errWindowsOnly.Error(), "Unknown"} }
func CheckHiddenAreas(Disk) HiddenAreas       { return HiddenAreas{Detail: errWindowsOnly.Error()} }
func CheckHealth(Disk) Health                 { return Health{"Unavailable", errWindowsOnly.Error()} }
func ExecutableDir() string                   { return "." }
