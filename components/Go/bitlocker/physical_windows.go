package bitlocker

import (
	"context"
	"errors"
	"fmt"
	"os"
	"syscall"

	"geckofe/disk"
)

// OpenPhysical opens only an approved non-boot, read-only disk. The returned
// guard checks the open handle, a fresh identity and the complete approved inventory.
func OpenPhysical(expected disk.Disk, inventory []disk.Expectation, boot int) (*os.File, func(context.Context) error, error) {
	if expected.Number < 0 || boot < 0 || expected.Number == boot || expected.ReadOnly == nil || !*expected.ReadOnly || len(inventory) == 0 {
		return nil, nil, errors.New("BitLocker access requires an approved non-boot read-only source and full inventory")
	}
	found := false
	for _, e := range inventory {
		if e.Disk.Number == expected.Number {
			if err := disk.Same(expected, e.Disk); err != nil {
				return nil, nil, err
			}
			if e.Access != disk.Protected && e.Access != disk.MountedReadOnly && e.Access != disk.ReadOnly {
				return nil, nil, errors.New("source inventory access is not read-only")
			}
			found = true
		}
	}
	if !found {
		return nil, nil, errors.New("source is absent from approved inventory")
	}
	path := fmt.Sprintf(`\\.\PhysicalDrive%d`, expected.Number)
	p, err := syscall.UTF16PtrFromString(path)
	if err != nil {
		return nil, nil, err
	}
	h, err := syscall.CreateFile(p, syscall.GENERIC_READ, syscall.FILE_SHARE_READ|syscall.FILE_SHARE_WRITE, nil, syscall.OPEN_EXISTING, 0, 0)
	if err != nil {
		return nil, nil, err
	}
	f := os.NewFile(uintptr(h), path)
	guard := func(ctx context.Context) error {
		if err := ctx.Err(); err != nil {
			return err
		}
		for _, inspect := range []func() (disk.Disk, error){
			func() (disk.Disk, error) { return disk.InspectOpen(f, expected.Number) },
			func() (disk.Disk, error) { return disk.Get(expected.Number) },
		} {
			actual, err := inspect()
			if err != nil {
				return err
			}
			if err := disk.Same(expected, actual); err != nil {
				return err
			}
			if actual.ReadOnly == nil || !*actual.ReadOnly {
				return errors.New("source read-only protection was removed")
			}
		}
		actual, err := disk.List()
		if err != nil {
			return err
		}
		return disk.Verify(actual, inventory)
	}
	if err := guard(context.Background()); err != nil {
		return nil, nil, errors.Join(err, f.Close())
	}
	return f, guard, nil
}

func Partitions(f *os.File, size int64) ([]Partition, error) {
	buf := make([]byte, 48+4096*144)
	var used uint32
	if err := syscall.DeviceIoControl(syscall.Handle(f.Fd()), 0x00070050, nil, 0, &buf[0], uint32(len(buf)), &used, nil); err != nil {
		return nil, err
	}
	if used < 48 {
		return nil, errors.New("truncated partition layout")
	}
	count := int(little.Uint32(buf[4:]))
	if count > 4096 || 48+count*144 > int(used) {
		return nil, errors.New("invalid partition layout size")
	}
	var out []Partition
	for i := 0; i < count; i++ {
		e := buf[48+i*144:]
		offset, length := int64(little.Uint64(e[8:])), int64(little.Uint64(e[16:]))
		if length == 0 {
			continue
		}
		if !within(offset, length, size) {
			return nil, errors.New("partition lies outside physical source")
		}
		out = append(out, Partition{Number: int(little.Uint32(e[24:])), Offset: offset, Size: length})
	}
	return out, nil
}
