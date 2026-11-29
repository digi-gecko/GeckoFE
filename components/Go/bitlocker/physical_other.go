//go:build !windows

package bitlocker

import (
	"context"
	"errors"
	"os"

	"geckofe/disk"
)

func OpenPhysical(disk.Disk, []disk.Expectation, int) (*os.File, func(context.Context) error, error) {
	return nil, nil, errors.New("BitLocker physical-disk access requires Windows")
}

func Partitions(*os.File, int64) ([]Partition, error) {
	return nil, errors.New("BitLocker physical partition inventory requires Windows")
}
