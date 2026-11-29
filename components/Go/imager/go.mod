module geckofe/imager

go 1.24.0

require (
	geckofe/bitlocker v0.0.0
	geckofe/disk v0.0.0
	geckofe/ewf v0.0.0
)

replace (
	geckofe/bitlocker => ../bitlocker
	geckofe/disk => ../disk
	geckofe/ewf => ../ewf
)
