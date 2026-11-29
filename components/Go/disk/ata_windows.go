//go:build windows

package disk

import (
	"encoding/binary"
	"errors"
	"fmt"
	"strings"
	"syscall"
)

const (
	ioctlAtaPassThrough  = 0x0004D02C
	ioctlScsiPassThrough = 0x0004D004

	// ATA_PASS_THROUGH_EX.AtaFlags.
	ataFlagsDrdyRequired = 0x01
	ataFlagsDataIn       = 0x02
	ataFlags48Bit        = 0x08

	ataIdentify          = 0xEC
	ataReadNativeMaxExt  = 0x27
	ataDeviceConfig      = 0xB1
	ataDcoIdentify       = 0xC2 // DEVICE CONFIGURATION feature: IDENTIFY
	ataSmart             = 0xB0
	ataSmartReadData     = 0xD0
	ataSmartReturnStatus = 0xDA

	storageProtocolSpecificProperty = 50
	protocolTypeNvme                = 3
	nvmeDataTypeLogPage             = 2
	nvmeLogHealth                   = 2

	// sizeof(ATA_PASS_THROUGH_EX) and sizeof(SCSI_PASS_THROUGH) on 64-bit Windows.
	ataHeaderSize  = 48
	scsiHeaderSize = 56
	senseSize      = 32
)

// ataTask is one ATA command: the registers in, and after a non-data command the registers out.
type ataTask struct {
	features, count, lbaLow, lbaMid, lbaHigh, device, command byte
	ext                                                       bool // a 48-bit command
	dataIn                                                    bool // returns one 512-byte page
}

// ataResult holds the output registers (low and, for 48-bit commands, high bytes) and data.
type ataResult struct {
	lbaLow, lbaMid, lbaHigh, lbaLowHigh, lbaMidHigh, lbaHighHigh byte
	data                                                         []byte
}

// ataDisk sends read-only ATA commands to a disk: by ATA pass-through, or through a USB bridge
// by SAT (SCSI ATA PASS-THROUGH(16)) when the bridge does not take ATA pass-through.
type ataDisk struct {
	h   syscall.Handle
	sat bool
}

// openATA opens the disk with the read and write access pass-through requires (the commands
// sent never write), confirms it is still the expected disk and finds a working route.
func openATA(d Disk) (*ataDisk, error) {
	h, err := openDisk(d.Number, true)
	if err != nil {
		return nil, err
	}
	if current, err := inspect(h, d.Number); err != nil || Same(d, current) != nil {
		syscall.CloseHandle(h)
		return nil, errors.New("the disk changed or could not be inspected")
	}
	a := &ataDisk{h: h}
	if _, err := a.run(ataTask{command: ataIdentify, dataIn: true}); err == nil {
		return a, nil
	}
	a.sat = true
	if _, err := a.run(ataTask{command: ataIdentify, dataIn: true}); err == nil {
		return a, nil
	}
	syscall.CloseHandle(h)
	return nil, errors.New("the disk does not accept ATA commands (not a SATA disk, or a USB bridge without ATA pass-through)")
}

func (a *ataDisk) close() { syscall.CloseHandle(a.h) }

func (a *ataDisk) run(t ataTask) (ataResult, error) {
	if a.sat {
		return a.runSAT(t)
	}
	data := 0
	if t.dataIn {
		data = 512
	}
	buffer := make([]byte, ataHeaderSize+data)
	binary.LittleEndian.PutUint16(buffer[0:], ataHeaderSize)
	flags := uint16(ataFlagsDrdyRequired)
	if t.dataIn {
		flags |= ataFlagsDataIn
	}
	if t.ext {
		flags |= ataFlags48Bit
	}
	binary.LittleEndian.PutUint16(buffer[2:], flags)
	binary.LittleEndian.PutUint32(buffer[8:], uint32(data))
	binary.LittleEndian.PutUint32(buffer[12:], 10) // seconds
	binary.LittleEndian.PutUint64(buffer[24:], ataHeaderSize)
	copy(buffer[40:48], []byte{t.features, t.count, t.lbaLow, t.lbaMid, t.lbaHigh, t.device, t.command, 0})
	out, err := passThrough(a.h, ioctlAtaPassThrough, buffer)
	if err != nil {
		return ataResult{}, err
	}
	// The output task files: previous (high bytes of a 48-bit result) at 32, current at 40;
	// current holds Error, Count, LBA low/mid/high, Device, Status.
	prev, cur := out[32:40], out[40:48]
	if cur[6]&0x01 != 0 {
		return ataResult{}, fmt.Errorf("the disk rejected ATA command 0x%02X (error 0x%02X)", t.command, cur[0])
	}
	r := ataResult{lbaLow: cur[2], lbaMid: cur[3], lbaHigh: cur[4], lbaLowHigh: prev[2], lbaMidHigh: prev[3], lbaHighHigh: prev[4]}
	if t.dataIn {
		r.data = out[ataHeaderSize : ataHeaderSize+512]
	}
	return r, nil
}

// runSAT sends the command in an ATA PASS-THROUGH(16) CDB. A non-data command asks for its
// registers back (CK_COND), which arrive in the ATA Status Return sense descriptor.
func (a *ataDisk) runSAT(t ataTask) (ataResult, error) {
	data := 0
	if t.dataIn {
		data = 512
	}
	buffer := make([]byte, scsiHeaderSize+senseSize+data)
	binary.LittleEndian.PutUint16(buffer[0:], scsiHeaderSize)
	buffer[6] = 16        // CdbLength
	buffer[7] = senseSize // SenseInfoLength
	buffer[8] = 2         // SCSI_IOCTL_DATA_UNSPECIFIED
	if t.dataIn {
		buffer[8] = 1 // SCSI_IOCTL_DATA_IN
	}
	binary.LittleEndian.PutUint32(buffer[12:], uint32(data))
	binary.LittleEndian.PutUint32(buffer[16:], 10)
	binary.LittleEndian.PutUint64(buffer[24:], scsiHeaderSize+senseSize)
	binary.LittleEndian.PutUint32(buffer[32:], scsiHeaderSize)
	cdb := buffer[36:52]
	cdb[0] = 0x85
	protocol := byte(3) // non-data
	if t.dataIn {
		protocol = 4 // PIO data-in
	}
	cdb[1] = protocol << 1
	if t.ext {
		cdb[1] |= 1
	}
	if t.dataIn {
		cdb[2] = 0x0E // T_DIR from device, BYT_BLOK, length in the count field
	} else {
		cdb[2] = 0x20 // CK_COND: return the registers
	}
	cdb[4], cdb[6], cdb[8], cdb[10], cdb[12], cdb[13], cdb[14] = t.features, t.count, t.lbaLow, t.lbaMid, t.lbaHigh, t.device, t.command
	out, err := passThrough(a.h, ioctlScsiPassThrough, buffer)
	if err != nil {
		return ataResult{}, err
	}
	sense := out[scsiHeaderSize : scsiHeaderSize+senseSize]
	if t.dataIn {
		if out[2] != 0 { // ScsiStatus
			return ataResult{}, fmt.Errorf("the USB bridge rejected ATA command 0x%02X (SCSI status 0x%02X)", t.command, out[2])
		}
		return ataResult{data: out[scsiHeaderSize+senseSize : scsiHeaderSize+senseSize+512]}, nil
	}
	// Descriptor-format sense (0x72): descriptors from byte 8; type 0x09 is ATA Status Return.
	if sense[0]&0x7F != 0x72 {
		return ataResult{}, errors.New("the USB bridge did not return the ATA registers")
	}
	for at := 8; at+14 <= len(sense) && at < 8+int(sense[7]); at += 2 + int(sense[at+1]) {
		if d := sense[at:]; d[0] == 0x09 {
			if d[13]&0x01 != 0 {
				return ataResult{}, fmt.Errorf("the disk rejected ATA command 0x%02X (error 0x%02X)", t.command, d[3])
			}
			return ataResult{lbaLow: d[7], lbaMid: d[9], lbaHigh: d[11], lbaLowHigh: d[6], lbaMidHigh: d[8], lbaHighHigh: d[10]}, nil
		}
	}
	return ataResult{}, errors.New("the USB bridge did not return the ATA registers")
}

func passThrough(h syscall.Handle, code uint32, buffer []byte) ([]byte, error) {
	var returned uint32
	if err := syscall.DeviceIoControl(h, code, &buffer[0], uint32(len(buffer)), &buffer[0], uint32(len(buffer)), &returned, nil); err != nil {
		return nil, err
	}
	return buffer, nil
}

// CheckHiddenAreas compares the host-addressable size with the native and factory maximums.
// It sends only ATA commands that read; nothing on the disk changes.
func CheckHiddenAreas(d Disk) HiddenAreas {
	h := checkHiddenAreas(d)
	h.Text = h.Summary(max(512, d.SectorSize))
	return h
}

func checkHiddenAreas(d Disk) HiddenAreas {
	if d.NoMedia || !d.Known() {
		return HiddenAreas{Detail: "the disk could not be inspected"}
	}
	if d.Bus == "NVMe" {
		return HiddenAreas{Detail: "NVMe disks have no HPA or DCO"}
	}
	a, err := openATA(d)
	if err != nil {
		return HiddenAreas{Detail: err.Error()}
	}
	defer a.close()
	identify, err := a.run(ataTask{command: ataIdentify, dataIn: true})
	if err != nil {
		return HiddenAreas{Detail: err.Error()}
	}
	h := HiddenAreas{Checked: true, UserSectors: userSectors(identify.data)}
	route := "ATA"
	if a.sat {
		route = "SAT (USB bridge)"
	}
	var notes, unread []string
	if hpaSupported(identify.data) {
		if r, err := a.run(ataTask{command: ataReadNativeMaxExt, device: 0x40, ext: true}); err == nil {
			h.NativeSectors = lba48(r.lbaLow, r.lbaMid, r.lbaHigh, r.lbaLowHigh, r.lbaMidHigh, r.lbaHighHigh) + 1
			if h.NativeSectors < h.UserSectors {
				// The native maximum is never below the user size: the bridge did not pass the registers back.
				notes = append(notes, fmt.Sprintf("native maximum reported as %d sectors, below the user size", h.NativeSectors))
				unread = append(unread, "the native maximum (HPA)")
				h.NativeSectors = 0
			}
		} else {
			notes = append(notes, "native maximum not read: "+err.Error())
			unread = append(unread, "the native maximum (HPA)")
		}
	} else {
		h.NativeSectors = h.UserSectors
		notes = append(notes, "the disk does not support HPA")
	}
	if dcoSupported(identify.data) {
		if r, err := a.run(ataTask{command: ataDeviceConfig, features: ataDcoIdentify, dataIn: true}); err == nil {
			if sectors, ok := dcoSectors(r.data); ok {
				h.DcoSectors = sectors
			} else {
				notes = append(notes, "DCO page not valid")
				unread = append(unread, "the factory maximum (DCO)")
			}
		} else {
			// A frozen or locked disk refuses DCO commands until power-cycled.
			notes = append(notes, "DCO not read: "+err.Error())
			unread = append(unread, "the factory maximum (DCO)")
		}
	} else {
		notes = append(notes, "the disk does not support DCO")
	}
	h = compareHidden(h)
	h.Unread = strings.Join(unread, " and ")
	h.Detail = "via " + route
	if len(notes) > 0 {
		h.Detail += "; " + strings.Join(notes, "; ")
	}
	return h
}

// CheckHealth reads the disk's own health report: SMART for ATA disks (directly or through a
// USB bridge), the health log for NVMe disks. Nothing on the disk changes.
func CheckHealth(d Disk) Health {
	if d.NoMedia || !d.Known() {
		return Health{"Unavailable", "The disk could not be inspected."}
	}
	if d.Bus == "NVMe" {
		return nvmeHealthOf(d)
	}
	a, err := openATA(d)
	if err != nil {
		return Health{"Unavailable", "Not reported: " + err.Error()}
	}
	defer a.close()
	smart := ataTask{command: ataSmart, lbaMid: 0x4F, lbaHigh: 0xC2}
	read := smart
	read.features, read.count, read.dataIn = ataSmartReadData, 1, true
	page, err := a.run(read)
	if err != nil {
		return Health{"Unavailable", "SMART not available: " + err.Error()}
	}
	status := smart
	status.features = ataSmartReturnStatus
	exceeded := false
	if r, err := a.run(status); err == nil {
		exceeded = r.lbaMid == 0xF4 && r.lbaHigh == 0x2C
	}
	return ataHealth(page.data, exceeded)
}

// nvmeHealthOf asks the NVMe driver for the SMART / Health Information log page.
func nvmeHealthOf(d Disk) Health {
	h, err := openDisk(d.Number, false)
	if err != nil {
		return Health{"Unavailable", err.Error()}
	}
	defer syscall.CloseHandle(h)
	// STORAGE_PROPERTY_QUERY followed by STORAGE_PROTOCOL_SPECIFIC_DATA (40 bytes) and the page.
	query := make([]byte, 8+40+512)
	binary.LittleEndian.PutUint32(query[0:], storageProtocolSpecificProperty)
	binary.LittleEndian.PutUint32(query[8:], protocolTypeNvme)
	binary.LittleEndian.PutUint32(query[12:], nvmeDataTypeLogPage)
	binary.LittleEndian.PutUint32(query[16:], nvmeLogHealth)
	binary.LittleEndian.PutUint32(query[24:], 40)  // ProtocolDataOffset, from the protocol data
	binary.LittleEndian.PutUint32(query[28:], 512) // ProtocolDataLength
	out, err := ioctl(h, ioctlStorageQueryProperty, query, len(query))
	if err != nil {
		return Health{"Unavailable", "NVMe health log not available: " + err.Error()}
	}
	// STORAGE_PROTOCOL_DATA_DESCRIPTOR: Version, Size, then the protocol data; the page follows it.
	if len(out) < 8+40+512 {
		return Health{"Unavailable", "NVMe health log truncated"}
	}
	offset := 8 + int(binary.LittleEndian.Uint32(out[8+16:]))
	if offset+512 > len(out) {
		return Health{"Unavailable", "NVMe health log truncated"}
	}
	return nvmeHealth(out[offset : offset+512])
}
