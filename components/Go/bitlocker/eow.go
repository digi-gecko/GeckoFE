package bitlocker

import (
	"bytes"
	"errors"
	"fmt"
	"hash"
	"io"
	"math"
	"sort"
)

const maxEOWAllocation = 64 << 20
const maxEOWTotalAllocation = 128 << 20

type eowMap struct {
	region region
	block  int64
	bits   []byte
	count  uint32
}

func (m eowMap) encrypted(at int64) (bool, bool) {
	if m.block <= 0 || at < m.region.start || at >= m.region.start+m.region.size {
		return false, false
	}
	index := uint64((at - m.region.start) / m.block)
	if index >= uint64(m.count) {
		return false, false
	}
	return m.bits[index/8]&(1<<uint(index%8)) != 0, true
}

type eowDescriptor struct {
	logicalSector  uint32
	physicalSector uint32
	relocation     uint32
	logAreaSize    uint32
	logEntrySize   uint32
	firstOffset    int64
	secondOffset   int64
	offsets        []int64
}

func readEOWDescriptor(r io.ReaderAt, at, size int64, sector int, digest hash.Hash) (eowDescriptor, error) {
	var out eowDescriptor
	if !within(at, 4096, size) || at%int64(sector) != 0 {
		return out, errors.New("used-space-only EOW descriptor lies outside the partition or is unaligned")
	}
	data, err := readAt(r, at, 4096)
	if err != nil {
		return out, fmt.Errorf("read used-space-only EOW descriptor: %w", err)
	}
	if string(data[:8]) != "FVE-EOW\x00" || little.Uint16(data[8:]) != 56 {
		return out, errors.New("unsupported or damaged used-space-only EOW descriptor")
	}
	dataSize := int(little.Uint16(data[10:]))
	out.logicalSector = little.Uint32(data[12:])
	out.physicalSector = little.Uint32(data[16:])
	out.relocation = little.Uint32(data[20:])
	out.logAreaSize = little.Uint32(data[24:])
	out.logEntrySize = little.Uint32(data[28:])
	firstOffset := little.Uint64(data[40:])
	secondOffset := little.Uint64(data[48:])
	if firstOffset > math.MaxInt64 || secondOffset > math.MaxInt64 {
		return out, errors.New("invalid used-space-only EOW descriptor copy offsets")
	}
	out.firstOffset = int64(firstOffset)
	out.secondOffset = int64(secondOffset)
	count := little.Uint32(data[32:])
	if count == 0 || count > 64 || 56+int(count)*8 > dataSize || dataSize > 4096 {
		return out, errors.New("invalid used-space-only EOW descriptor map count or size")
	}
	if out.logicalSector != uint32(sector) ||
		(out.physicalSector != 512 && out.physicalSector != 4096) ||
		out.physicalSector%out.logicalSector != 0 ||
		out.relocation < out.physicalSector ||
		out.relocation%out.physicalSector != 0 ||
		out.logAreaSize > maxEOWAllocation ||
		(out.logAreaSize != 0 && out.logEntrySize == 0) {
		return out, errors.New("unsupported used-space-only EOW geometry")
	}
	for i := uint32(0); i < count; i++ {
		offset := little.Uint64(data[56+int(i)*8:])
		if offset > math.MaxInt64 || int64(offset)%int64(out.physicalSector) != 0 {
			return eowDescriptor{}, errors.New("invalid used-space-only EOW map offset")
		}
		for _, prior := range out.offsets {
			if prior == int64(offset) {
				return eowDescriptor{}, errors.New("duplicate used-space-only EOW map offset")
			}
		}
		out.offsets = append(out.offsets, int64(offset))
	}
	if digest != nil {
		_, _ = digest.Write(data)
	}
	return out, nil
}

func sameEOWDescriptor(a, b eowDescriptor) bool {
	if a.logicalSector != b.logicalSector || a.physicalSector != b.physicalSector ||
		a.relocation != b.relocation || a.logAreaSize != b.logAreaSize ||
		a.logEntrySize != b.logEntrySize || a.firstOffset != b.firstOffset ||
		a.secondOffset != b.secondOffset || len(a.offsets) != len(b.offsets) {
		return false
	}
	for i := range a.offsets {
		if a.offsets[i] != b.offsets[i] {
			return false
		}
	}
	return true
}

func parseUsedSpaceEOW(r io.ReaderAt, boot []byte, v *Volume, digest hash.Hash) error {
	first := int64(little.Uint64(boot[200:]))
	second := int64(little.Uint64(boot[208:]))
	if first == 0 || second == 0 || first == second {
		return errors.New("used-space-only EOW descriptor copies are missing or duplicated")
	}
	descriptorA, err := readEOWDescriptor(r, first, v.Size, v.SectorSize, digest)
	if err != nil {
		return err
	}
	descriptorB, err := readEOWDescriptor(r, second, v.Size, v.SectorSize, digest)
	if err != nil {
		return err
	}
	if !sameEOWDescriptor(descriptorA, descriptorB) {
		return errors.New("used-space-only EOW descriptor copies disagree")
	}
	if descriptorA.firstOffset != first || descriptorA.secondOffset != second {
		return errors.New("used-space-only EOW descriptor pointers do not match the volume header")
	}
	for _, offset := range []int64{first, second} {
		v.metadata = append(v.metadata, region{offset, 4096})
	}

	var totalMapSize int64
	for index, offset := range descriptorA.offsets {
		if !within(offset, 60, v.Size) {
			return errors.New("used-space-only EOW map offset lies outside the partition")
		}
		header, err := readAt(r, offset, 60)
		if err != nil {
			return fmt.Errorf("read used-space-only EOW map header: %w", err)
		}
		if string(header[:10]) != "FVE-EOWBM\x00" || little.Uint16(header[10:]) != 60 {
			return errors.New("unsupported or damaged used-space-only EOW map")
		}
		mapSize := int64(little.Uint32(header[12:]))
		mapIndex := little.Uint32(header[16:])
		volumeRegion := region{int64(little.Uint64(header[20:])), int64(little.Uint64(header[28:]))}
		logOffset := int64(little.Uint64(header[36:]))
		firstRecord := int64(little.Uint32(header[44:]))
		secondRecord := int64(little.Uint32(header[48:]))
		recordSize := int64(little.Uint32(header[52:]))
		if mapIndex != uint32(index) || mapSize < 60 || mapSize > maxEOWAllocation ||
			!within(offset, mapSize, v.Size) || volumeRegion.start < 0 ||
			!within(volumeRegion.start, volumeRegion.size, v.Size) ||
			volumeRegion.start%int64(v.SectorSize) != 0 ||
			volumeRegion.size%int64(v.SectorSize) != 0 ||
			volumeRegion.start%int64(descriptorA.relocation) != 0 ||
			recordSize < 36 || recordSize > maxEOWAllocation ||
			firstRecord < 60 || secondRecord < 60 ||
			!within(firstRecord, recordSize, mapSize) ||
			!within(secondRecord, recordSize, mapSize) ||
			overlap(region{firstRecord, recordSize}, region{secondRecord, recordSize}) {
			return errors.New("invalid used-space-only EOW map bounds or geometry")
		}
		if mapSize > maxEOWTotalAllocation-totalMapSize {
			return errors.New("used-space-only EOW maps exceed the supported aggregate size")
		}
		totalMapSize += mapSize
		mapData, err := readAt(r, offset, int(mapSize))
		if err != nil {
			return fmt.Errorf("read used-space-only EOW map: %w", err)
		}
		if digest != nil {
			_, _ = digest.Write(mapData)
		}
		reservedMapSize := alignEOW(mapSize, int64(descriptorA.physicalSector))
		if !within(offset, reservedMapSize, v.Size) {
			return errors.New("used-space-only EOW map reservation lies outside the partition")
		}
		v.metadata = append(v.metadata, region{offset, reservedMapSize})
		if logOffset != 0 {
			if descriptorA.logAreaSize == 0 || logOffset%int64(descriptorA.physicalSector) != 0 {
				return errors.New("invalid used-space-only EOW relocation log")
			}
			logSize := alignEOW(int64(descriptorA.logAreaSize), int64(descriptorA.physicalSector))
			if !within(logOffset, logSize, v.Size) {
				return errors.New("used-space-only EOW relocation log lies outside the partition")
			}
			logData, err := readAt(r, logOffset, int(logSize))
			if err != nil {
				return fmt.Errorf("read used-space-only EOW relocation log: %w", err)
			}
			if err := validateEOWLog(logData, v.Size, descriptorA, volumeRegion); err != nil {
				clear(logData)
				return err
			}
			if digest != nil {
				_, _ = digest.Write(logData)
			}
			clear(logData)
			v.metadata = append(v.metadata, region{logOffset, logSize})
		}

		recordA, err := parseEOWRecord(mapData[firstRecord:firstRecord+recordSize], descriptorA.physicalSector, descriptorA.relocation, volumeRegion.size)
		if err != nil {
			return fmt.Errorf("first used-space-only EOW record: %w", err)
		}
		recordB, err := parseEOWRecord(mapData[secondRecord:secondRecord+recordSize], descriptorA.physicalSector, descriptorA.relocation, volumeRegion.size)
		if err != nil {
			return fmt.Errorf("second used-space-only EOW record: %w", err)
		}
		if recordA.sequence == recordB.sequence {
			return errors.New("used-space-only EOW records have an ambiguous sequence")
		}
		if recordA.sequence > recordB.sequence {
			v.eowMaps = append(v.eowMaps, eowMap{
				region: volumeRegion,
				block:  recordA.block,
				bits:   recordA.bits,
				count:  recordA.count,
			})
		} else {
			v.eowMaps = append(v.eowMaps, eowMap{
				region: volumeRegion,
				block:  recordB.block,
				bits:   recordB.bits,
				count:  recordB.count,
			})
		}
	}
	sort.Slice(v.eowMaps, func(i, j int) bool { return v.eowMaps[i].region.start < v.eowMaps[j].region.start })
	return validateEOWCoverage(v)
}

func validateEOWLog(data []byte, volumeSize int64, descriptor eowDescriptor, volumeRegion region) error {
	sector := int(descriptor.physicalSector)
	if len(data) < 2*sector || len(data)%sector != 0 {
		return errors.New("invalid used-space-only EOW relocation-log geometry")
	}
	header := data[:50]
	backup := data[len(data)-sector : len(data)-sector+50]
	for _, current := range [][]byte{header, backup} {
		if string(current[:10]) != "OLRDHEVF2\x00" ||
			little.Uint16(current[10:]) != 1 ||
			little.Uint16(current[12:]) != 2 ||
			int64(little.Uint64(current[18:])) != volumeSize ||
			little.Uint32(current[26:]) != descriptor.relocation ||
			little.Uint32(current[30:]) != descriptor.logEntrySize ||
			little.Uint32(current[34:]) != 32 ||
			little.Uint32(current[38:]) != 2 ||
			int64(little.Uint64(current[42:])) != volumeRegion.start {
			return errors.New("unsupported or inconsistent used-space-only EOW relocation-log header")
		}
	}
	if !bytes.Equal(header, backup) ||
		!allZero(data[50:sector]) ||
		!allZero(data[len(data)-sector+50:]) ||
		!allZero(data[sector:len(data)-sector]) {
		return errors.New("used-space-only EOW relocation log is active or not safely understood")
	}
	return nil
}

func allZero(data []byte) bool {
	for _, value := range data {
		if value != 0 {
			return false
		}
	}
	return true
}

type eowRecord struct {
	sequence uint32
	count    uint32
	bits     []byte
	block    int64
}

func parseEOWRecord(data []byte, physicalSector, blockSize uint32, volumeRegionSize int64) (eowRecord, error) {
	var out eowRecord
	if len(data) < 36 || string(data[:10]) != "FVE-EOWBR\x00" || little.Uint16(data[10:]) != 36 {
		return out, errors.New("unsupported or damaged EOW block record")
	}
	if little.Uint32(data[12:]) != physicalSector {
		return out, errors.New("unsupported EOW block-record sector size")
	}
	count := little.Uint32(data[16:])
	bitmapSize := (uint64(count) + 7) / 8
	if count == 0 || bitmapSize > uint64(len(data)-36) ||
		uint64(count)*uint64(blockSize) < uint64(volumeRegionSize) {
		return out, errors.New("invalid EOW block record bitmap coverage")
	}
	out.sequence = little.Uint32(data[20:])
	out.count = count
	out.block = int64(blockSize)
	out.bits = append([]byte(nil), data[36:36+int(bitmapSize)]...)
	return out, nil
}

func validateEOWCoverage(v *Volume) error {
	if len(v.eowMaps) == 0 {
		return errors.New("used-space-only volume has no EOW encryption maps")
	}
	end := int64(0)
	for _, m := range v.eowMaps {
		if m.region.start != end {
			return errors.New("used-space-only EOW maps have a gap or overlap")
		}
		end += m.region.size
	}
	if end != v.Size {
		return errors.New("used-space-only EOW maps do not cover the partition")
	}
	return nil
}

func alignEOW(value, alignment int64) int64 {
	if value%alignment == 0 {
		return value
	}
	return value + alignment - value%alignment
}
