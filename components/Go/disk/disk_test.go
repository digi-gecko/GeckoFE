package disk

import (
	"encoding/binary"
	"reflect"
	"strings"
	"testing"
)

func sector(offset int, text string) []byte {
	p := make([]byte, 512)
	copy(p[offset:], text)
	return p
}

func TestClassify(t *testing.T) {
	toGo := sector(3, "MSWIN4.1")
	copy(toGo[424:], bitLockerIdentifier[:])
	for _, c := range []struct {
		sector []byte
		kind   volumeKind
		name   string
	}{
		{sector(3, "-FVE-FS-"), bitLocker, "BitLocker"},
		{toGo, bitLocker, "BitLocker"},
		{sector(3, "MSWIN4.1"), unrecognised, "unrecognised"},
		{sector(3, "NTFS    "), plain, "NTFS"},
		{sector(3, "EXFAT   "), plain, "exFAT"},
		{sector(82, "FAT32   "), plain, "FAT32"},
		{sector(54, "FAT16   "), plain, "FAT"},
		{sector(0, "LUKS\xba\xbe\x00\x02"), encrypted, "LUKS (Linux encryption)"},
		{sector(32, "NXSB"), possiblyEncrypted, "APFS (FileVault cannot be confirmed without the password)"},
		{random(512), possiblyEncrypted, "no filesystem; contents look random (possibly VeraCrypt, TrueCrypt or other encryption)"},
		{make([]byte, 512), unrecognised, "unrecognised"},
		{make([]byte, 100), unrecognised, "unrecognised"},
	} {
		if kind, name := classify(c.sector); kind != c.kind || name != c.name {
			t.Fatalf("%q at 3: %v %s, want %v %s", c.sector[3:11], kind, name, c.kind, c.name)
		}
	}
}

// random is deterministic pseudo-random data, as an encrypted sector looks.
func random(n int) []byte {
	p := make([]byte, n)
	state := uint32(2463534242)
	for i := range p {
		state ^= state << 13
		state ^= state >> 17
		state ^= state << 5
		p[i] = byte(state)
	}
	return p
}

func TestEncryptionSignatures(t *testing.T) {
	// Filesystem headers, text and patterns are not taken for encryption.
	text := []byte(strings.Repeat("The quick brown fox jumps over the lazy dog. 0123456789 ", 10)[:512])
	pattern := make([]byte, 512)
	for i := range pattern {
		pattern[i] = byte(i)
	}
	for name, p := range map[string][]byte{"zeros": make([]byte, 512), "text": text, "pattern": pattern, "NTFS": sector(3, "NTFS    ")} {
		if looksRandom(p) {
			t.Fatalf("%s taken for random data", name)
		}
	}
	if kind, name := classifyPartition(partition{gptType: appleCoreStorage}, make([]byte, 512)); kind != encrypted || !strings.Contains(name, "FileVault 2") {
		t.Fatal("Core Storage not reported as FileVault 2:", name)
	}
	if kind, _ := classifyPartition(partition{gptType: appleAPFS}, make([]byte, 512)); kind != possiblyEncrypted {
		t.Fatal("APFS not reported as possibly encrypted")
	}
	if kind, _ := classifyPartition(partition{gptType: basicDataPartition}, sector(3, "NTFS    ")); kind != plain {
		t.Fatal("a basic data partition changed kind")
	}
	track := make([]byte, 63*512)
	copy(track[700:], "VeraCrypt Boot Loader")
	if got := bootLoaderEncryption(track); !strings.HasPrefix(got, "VeraCrypt") {
		t.Fatal("VeraCrypt boot loader not found:", got)
	}
	if bootLoaderEncryption(make([]byte, 63*512)) != "" {
		t.Fatal("an empty boot track reported a boot loader")
	}
	for _, c := range []struct {
		found          []string
		possible, fail bool
		want           string
	}{
		{[]string{"BitLocker", "LUKS (Linux encryption)"}, true, false, "BitLocker; LUKS (Linux encryption)"},
		{nil, true, true, "Possibly encrypted"},
		{nil, false, true, "Unknown"},
		{nil, false, false, "None"},
	} {
		if got := encryptionSummary(c.found, c.possible, c.fail); got != c.want {
			t.Fatalf("summary %q, want %q", got, c.want)
		}
	}
}

// identifyPage builds an IDENTIFY DEVICE page with 48-bit addressing and the given features.
func identifyPage(sectors uint64, hpa, dco bool) []byte {
	p := make([]byte, 512)
	var w82, w83 uint16 = 0, 1 << 10
	if hpa {
		w82 |= 1 << 10
	}
	if dco {
		w83 |= 1 << 11
	}
	binary.LittleEndian.PutUint16(p[164:], w82)
	binary.LittleEndian.PutUint16(p[166:], w83)
	binary.LittleEndian.PutUint64(p[200:], sectors)
	binary.LittleEndian.PutUint32(p[120:], uint32(min(sectors, 0x0FFFFFFF)))
	return p
}

func TestHiddenAreas(t *testing.T) {
	identify := identifyPage(976773168, true, true)
	if userSectors(identify) != 976773168 || !hpaSupported(identify) || !dcoSupported(identify) {
		t.Fatal("IDENTIFY words not read")
	}
	small := make([]byte, 512) // 28-bit only
	binary.LittleEndian.PutUint32(small[120:], 1000)
	if userSectors(small) != 1000 {
		t.Fatal("28-bit sector count not read")
	}
	dcoPage := make([]byte, 512)
	binary.LittleEndian.PutUint16(dcoPage, 2)
	binary.LittleEndian.PutUint64(dcoPage[6:], 1953525167)
	if n, ok := dcoSectors(dcoPage); !ok || n != 1953525168 {
		t.Fatal("DCO maximum not read:", n)
	}
	if _, ok := dcoSectors(make([]byte, 512)); ok {
		t.Fatal("a DCO page without a revision was accepted")
	}
	if got := lba48(0x01, 0x02, 0x03, 0x04, 0x05, 0x06); got != 0x060504030201 {
		t.Fatalf("lba48 = %x", got)
	}
	hidden := compareHidden(HiddenAreas{Checked: true, UserSectors: 1000, NativeSectors: 1200, DcoSectors: 1500})
	if !hidden.HPA || !hidden.DCO {
		t.Fatal("HPA and DCO not detected")
	}
	if s := hidden.Summary(512); !strings.Contains(s, "HPA hides 200 sectors") || !strings.Contains(s, "DCO hides 300 sectors") || !strings.Contains(s, "1000 of 1500") {
		t.Fatal("summary:", s)
	}
	clean := compareHidden(HiddenAreas{Checked: true, UserSectors: 1000, NativeSectors: 1000, DcoSectors: 1000})
	if clean.HPA || clean.DCO || !strings.HasPrefix(clean.Summary(512), "None") {
		t.Fatal("a clean disk reported hidden areas:", clean.Summary(512))
	}
	// A USB bridge that does not return the registers leaves the native maximum unread: never "None".
	unread := compareHidden(HiddenAreas{Checked: true, UserSectors: 1000, Unread: "the native maximum (HPA)"})
	if s := unread.Summary(512); unread.HPA || !strings.HasPrefix(s, "Unknown: the native maximum (HPA) could not be read") {
		t.Fatal("an unread HPA check was reported as:", s)
	}
	if !strings.HasPrefix((HiddenAreas{Detail: "NVMe"}).Summary(512), "Not checked") {
		t.Fatal("an unchecked disk was not reported as such")
	}
}

func smartPage(attributes map[byte]uint64) []byte {
	p := make([]byte, 512)
	i := 0
	for id, raw := range attributes {
		entry := p[2+i*12:]
		entry[0] = id
		for b := 0; b < 6; b++ {
			entry[5+b] = byte(raw >> (8 * b))
		}
		i++
	}
	return p
}

func TestHealth(t *testing.T) {
	if h := ataHealth(smartPage(map[byte]uint64{9: 12345, 194: 0x00000300000029, 5: 0}), false); h.Status != "OK" ||
		!strings.Contains(h.Details, "Power-on hours: 12345") || !strings.Contains(h.Details, "Temperature: 41 °C") {
		t.Fatalf("healthy ATA disk: %+v", h)
	}
	if h := ataHealth(smartPage(map[byte]uint64{197: 8}), false); h.Status != "Warning" || !strings.Contains(h.Details, "Pending (unstable) sectors: 8") {
		t.Fatalf("pending sectors: %+v", h)
	}
	if h := ataHealth(smartPage(nil), true); h.Status != "Failing" {
		t.Fatalf("threshold exceeded: %+v", h)
	}
	nvme := make([]byte, 512)
	binary.LittleEndian.PutUint16(nvme[1:], 273+38)
	nvme[3], nvme[4], nvme[5] = 100, 10, 3
	binary.LittleEndian.PutUint64(nvme[128:], 2000)
	if h := nvmeHealth(nvme); h.Status != "OK" || !strings.Contains(h.Details, "Temperature: 38 °C") || !strings.Contains(h.Details, "Power-on hours: 2000") {
		t.Fatalf("healthy NVMe disk: %+v", h)
	}
	binary.LittleEndian.PutUint64(nvme[160:], 4)
	if h := nvmeHealth(nvme); h.Status != "Warning" {
		t.Fatalf("NVMe media errors: %+v", h)
	}
	nvme[0] = 0x04
	if h := nvmeHealth(nvme); h.Status != "Failing" || !strings.Contains(h.Details, "reliability degraded") {
		t.Fatalf("NVMe critical warning: %+v", h)
	}
}

type entry struct {
	offset, length int64
	number         uint32
	mbrType        byte
	gptType        [16]byte
}

func layout(style uint32, entries ...entry) []byte {
	p := make([]byte, layoutHeaderSize+len(entries)*partitionEntrySize)
	binary.LittleEndian.PutUint32(p, style)
	binary.LittleEndian.PutUint32(p[4:], uint32(len(entries)))
	for i, e := range entries {
		at := p[layoutHeaderSize+i*partitionEntrySize:]
		binary.LittleEndian.PutUint64(at[8:], uint64(e.offset))
		binary.LittleEndian.PutUint64(at[16:], uint64(e.length))
		binary.LittleEndian.PutUint32(at[24:], e.number)
		if style == 0 {
			at[32] = e.mbrType
		} else {
			copy(at[32:], e.gptType[:])
		}
	}
	return p
}

func TestParseLayout(t *testing.T) {
	mbr, isMBR, err := parseLayout(layout(0, entry{1 << 20, 1000, 1, 0x07, [16]byte{}}, entry{}, entry{2 << 20, 5000, 2, 0x0F, [16]byte{}}, entry{3 << 20, 1000, 5, 0x0B, [16]byte{}}))
	if err != nil || !isMBR || !reflect.DeepEqual(mbr, []partition{{1, 1 << 20, [16]byte{}, 1000}, {5, 3 << 20, [16]byte{}, 1000}}) {
		t.Fatalf("MBR parsing must skip empty and extended entries: %v %v", mbr, err)
	}
	gpt, isMBR, err := parseLayout(layout(1, entry{1 << 20, 100, 1, 0, microsoftReserved}, entry{2 << 20, 100, 2, 0, basicDataPartition}))
	if err != nil || isMBR || !reflect.DeepEqual(gpt, []partition{{2, 2 << 20, basicDataPartition, 100}}) {
		t.Fatalf("GPT parsing must skip the MSR: %v %v", gpt, err)
	}
	if s := describePartitions(gpt, false, 2<<20); !strings.Contains(s, "1 GPT partition") || !strings.Contains(s, "Partition 2 ends 100 bytes beyond the end") {
		t.Fatal("a partition past the end of the disk was not reported:", s)
	}
	if s := describePartitions(gpt, false, 3<<20); strings.Contains(s, "beyond") {
		t.Fatal("a partition inside the disk was reported as past its end:", s)
	}
	if raw, _, err := parseLayout(layout(2)); err != nil || len(raw) != 0 {
		t.Fatal("RAW disks have no partitions")
	}
	if _, _, err := parseLayout(make([]byte, 10)); err == nil {
		t.Fatal("truncated layout accepted")
	}
}

func TestAttributes(t *testing.T) {
	p := attributeRequest(boolPtr(true), nil)
	if binary.LittleEndian.Uint32(p) != 40 || binary.LittleEndian.Uint64(p[8:]) != 1 || binary.LittleEndian.Uint64(p[16:]) != 1 {
		t.Fatal("offline-only request")
	}
	p = attributeRequest(boolPtr(false), boolPtr(true))
	if binary.LittleEndian.Uint64(p[8:]) != 2 || binary.LittleEndian.Uint64(p[16:]) != 3 {
		t.Fatal("online read-only request")
	}
	a := make([]byte, 16)
	binary.LittleEndian.PutUint32(a, 16)
	binary.LittleEndian.PutUint64(a[8:], 3)
	if offline, readOnly, err := decodeAttributes(a); err != nil || !offline || !readOnly {
		t.Fatal("decode both flags")
	}
	if _, _, err := decodeAttributes(make([]byte, 8)); err == nil {
		t.Fatal("short attributes accepted")
	}
}

func TestDataPartitions(t *testing.T) {
	check := func(p []byte, want bool, what string) {
		t.Helper()
		if got, err := isDataPartition(p); err != nil || got != want {
			t.Fatalf("%s: %v %v", what, got, err)
		}
	}
	mbr := make([]byte, 144)
	mbr[32] = 0x07
	check(mbr, true, "MBR NTFS")
	mbr[32] = 0x27
	check(mbr, false, "MBR recovery partition")
	gpt := make([]byte, 144)
	binary.LittleEndian.PutUint32(gpt, 1)
	copy(gpt[32:], basicDataPartition[:])
	check(gpt, true, "GPT basic data")
	binary.LittleEndian.PutUint64(gpt[64:], 0x4000000000000000)
	check(gpt, false, "hidden GPT partition")
	gpt[29] = 1
	check(gpt, false, "service partition")

	// The reason names the partition, and the type or attribute that excluded it.
	reason := func(p []byte, want string) {
		t.Helper()
		if got, err := dataPartitionExclusion(p, 0); err != nil || got != want {
			t.Fatalf("got %q (%v), want %q", got, err, want)
		}
	}
	gpt[29] = 0
	binary.LittleEndian.PutUint32(gpt[24:], 3)
	binary.LittleEndian.PutUint64(gpt[64:], 0x8000000000000000)
	reason(gpt, "partition 3 is basic data but its GPT attributes 0x8000000000000000 say no drive letter.")
	// A read-only mount ignores "no drive letter", but not "hidden" or "platform required".
	if got, err := dataPartitionExclusion(gpt, gptNoDriveLetter); err != nil || got != "" || gptAttributes(gpt)&gptNoDriveLetter == 0 {
		t.Fatalf("no drive letter not ignored on read-only: %q %v", got, err)
	}
	binary.LittleEndian.PutUint64(gpt[64:], 0x4000000000000000)
	if got, _ := dataPartitionExclusion(gpt, gptNoDriveLetter); got != "partition 3 is basic data but its GPT attributes 0x4000000000000000 say hidden." {
		t.Fatalf("hidden partition given a letter on read-only: %q", got)
	}
	binary.LittleEndian.PutUint64(gpt[64:], 0x8000000000000001)
	if got, _ := dataPartitionExclusion(gpt, gptNoDriveLetter); got != "partition 3 is basic data but its GPT attributes 0x8000000000000001 say platform required, no drive letter." {
		t.Fatalf("platform-required partition given a letter on read-only: %q", got)
	}
	if gptAttributes(mbr) != 0 {
		t.Fatal("MBR partition has GPT attributes")
	}
	binary.LittleEndian.PutUint64(gpt[64:], 0)
	reason(gpt, "")
	copy(gpt[32:], efiSystemPartition[:])
	reason(gpt, "partition 3 is the EFI system partition.")
	copy(gpt[32:], recoveryPartition[:])
	reason(gpt, "partition 3 is a recovery partition.")
	copy(gpt[32:], microsoftReserved[:])
	reason(gpt, "partition 3 is GPT type E3C9E316-0B5C-4DB8-817D-F92DF00215AE, not basic data.")
	mbr[32] = 0x27
	binary.LittleEndian.PutUint32(mbr[24:], 4)
	reason(mbr, "partition 4 is MBR type 0x27, not a data partition type (0x07, 0x0B or 0x0C).")
}

func TestDescriptorText(t *testing.T) {
	p := make([]byte, 64)
	binary.LittleEndian.PutUint32(p[12:], 36)
	copy(p[36:], "  model  ")
	if value, err := descriptorText(p, 12); err != nil || value != "model" {
		t.Fatal(value, err)
	}
	copy(p[36:], "0000000005\x01\xff ")
	if value, err := descriptorText(p, 12); err != nil || value != `0000000005\x01\xFF` {
		t.Fatal("unprintable bytes not escaped:", value, err)
	}
	for _, offset := range []uint32{1, 35, 64, 999} {
		binary.LittleEndian.PutUint32(p[12:], offset)
		if _, err := descriptorText(p, 12); err == nil {
			t.Fatal(offset)
		}
	}
	binary.LittleEndian.PutUint32(p[12:], 63)
	p[63] = 'x'
	if _, err := descriptorText(p, 12); err == nil {
		t.Fatal("unterminated string accepted")
	}
}

func testDisk(number int, readOnly, offline bool) Disk {
	return Disk{Number: number, Identity: "id-" + string(rune('0'+number)), Size: 1 << 20, SectorSize: 512, ReadOnly: &readOnly, Offline: &offline}
}

func TestSame(t *testing.T) {
	want := testDisk(1, true, true)
	if err := Same(want, want); err != nil {
		t.Fatal(err)
	}
	for _, change := range []func(*Disk){
		func(d *Disk) { d.Number = 2 },
		func(d *Disk) { d.Identity = "different" },
		func(d *Disk) { d.Size = 2 << 20 },
		func(d *Disk) { d.SectorSize = 4096 },
		func(d *Disk) { d.Error = "unreadable" },
	} {
		got := want
		change(&got)
		if Same(want, got) == nil {
			t.Fatalf("%+v accepted as the same disk", got)
		}
	}
}

func TestVerify(t *testing.T) {
	boot, evidence, mounted, output, spare := testDisk(0, false, false), testDisk(1, true, true), testDisk(2, true, false), testDisk(3, false, false), testDisk(4, true, true)
	approved := []Expectation{{boot, BootMedia}, {evidence, ReadOnly}, {mounted, MountedReadOnly}, {output, Writable}, {spare, Protected}}
	current := []Disk{boot, evidence, mounted, output, spare}
	if err := Verify(current, approved); err != nil {
		t.Fatal(err)
	}
	for _, c := range []struct {
		what   string
		change func([]Disk) []Disk
		want   string
	}{
		{"new disk", func(d []Disk) []Disk { return append(d, testDisk(5, true, true)) }, "connected or disconnected: disk 5 (unknown model) was connected"},
		{"disk removed", func(d []Disk) []Disk { return d[:len(d)-1] }, "disk 4 (unknown model) was disconnected"},
		{"evidence made writable", func(d []Disk) []Disk { d[1] = testDisk(1, false, true); return d }, "disk 1: read-only protection was removed"},
		{"mounted disk taken offline", func(d []Disk) []Disk { d[2] = testDisk(2, true, true); return d }, "disk 2: went offline unexpectedly"},
		{"mounted disk made writable", func(d []Disk) []Disk { d[2] = testDisk(2, false, false); return d }, "disk 2: read-only protection was removed"},
		{"output made read-only", func(d []Disk) []Disk { d[3] = testDisk(3, true, false); return d }, "output disk"},
		{"spare brought online", func(d []Disk) []Disk { d[4] = testDisk(4, true, false); return d }, "disk 4: went online unexpectedly"},
		{"spare made writable", func(d []Disk) []Disk { d[4] = testDisk(4, false, true); return d }, "disk 4: read-only protection was removed"},
		{"device replaced", func(d []Disk) []Disk { d[1].Identity = "other"; return d }, "identity"},
		{"disk renumbered", func(d []Disk) []Disk { d[4].Number = 9; return d }, "was disconnected"},
		{"new disk takes the removed boot disk's number", func(d []Disk) []Disk { d[0].Identity = "other"; return d }, "identity"},
		{"boot media removed and a disk added", func(d []Disk) []Disk { return append(d[1:], testDisk(5, true, true)) }, "disk 5 (unknown model) was connected"},
	} {
		changed := c.change(append([]Disk(nil), current...))
		if err := Verify(changed, approved); err == nil || !strings.Contains(err.Error(), c.want) {
			t.Fatalf("%s: %v", c.what, err)
		}
	}
}

func TestVerifyAllowingArrivals(t *testing.T) {
	boot, evidence, output := testDisk(0, false, false), testDisk(1, true, true), testDisk(3, false, false)
	approved := []Expectation{{boot, BootMedia}, {evidence, ReadOnly}, {output, Writable}}
	current := []Disk{boot, evidence, output}
	if err := VerifyAllowingArrivals(append(current, testDisk(5, true, true)), approved); err != nil {
		t.Fatal("an offline read-only arrival was refused:", err)
	}
	if err := VerifyAllowingArrivals(append(current, Disk{Number: 6, Identity: "reader", NoMedia: true}), approved); err != nil {
		t.Fatal("an empty card reader arriving was refused:", err)
	}
	for _, c := range []struct {
		what  string
		disks []Disk
		want  string
	}{
		{"arrival online", append(append([]Disk(nil), current...), testDisk(5, true, false)), "not offline and read-only"},
		{"arrival writable", append(append([]Disk(nil), current...), testDisk(5, false, true)), "not offline and read-only"},
		{"arrival unreadable", append(append([]Disk(nil), current...), Disk{Number: 5}), "could not be read"},
		{"approved disk removed", []Disk{boot, output, testDisk(5, true, true)}, "disk 1 (unknown model) was disconnected"},
		{"evidence made writable", []Disk{boot, testDisk(1, false, true), output, testDisk(5, true, true)}, "read-only protection was removed"},
		{"device replaced", []Disk{boot, {Number: 1, Identity: "other", Size: 1 << 20, SectorSize: 512, ReadOnly: evidence.ReadOnly, Offline: evidence.Offline}, output}, "identity"},
	} {
		if err := VerifyAllowingArrivals(c.disks, approved); err == nil || !strings.Contains(err.Error(), c.want) {
			t.Fatalf("%s: %v", c.what, err)
		}
	}
	if err := Verify(append(current, testDisk(5, true, true)), approved); err == nil {
		t.Fatal("the strict guard accepted an arrival")
	}
}

// WinPE runs from RAM, so the boot media may be pulled during a session; nothing else may go.
func TestVerifyBootMediaRemoved(t *testing.T) {
	boot, evidence, output := testDisk(0, false, false), testDisk(1, true, true), testDisk(3, false, false)
	approved := []Expectation{{boot, BootMedia}, {evidence, ReadOnly}, {output, Writable}}
	if err := Verify([]Disk{evidence, output}, approved); err != nil {
		t.Fatal("removing the boot media stopped the guard:", err)
	}
	if err := Verify([]Disk{boot, evidence, output}, approved); err != nil {
		t.Fatal("the same boot media returning was refused:", err)
	}
	approved[0].Access = AnyAccess
	if err := Verify([]Disk{evidence, output}, approved); err == nil || !strings.Contains(err.Error(), "disk 0 (unknown model) was disconnected") {
		t.Fatal("a non-boot disk disappearing was accepted:", err)
	}
}
