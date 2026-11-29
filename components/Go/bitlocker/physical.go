package bitlocker

type Partition struct {
	Number int     `json:"number"`
	Offset int64   `json:"offset"`
	Size   int64   `json:"size"`
	Info   *Volume `json:"info,omitempty"`
	Error  string  `json:"error,omitempty"`
}
