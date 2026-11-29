package display

import (
	"reflect"
	"testing"
)

func TestChooseMode(t *testing.T) {
	modes := []Mode{{3840, 2160, 32, 60}, {1920, 1080, 32, 60}, {1920, 1080, 32, 30}, {1920, 1200, 32, 60}, {1920, 1080, 16, 75}, {1280, 720, 32, 60}}
	if m, ok := ChooseMode(Mode{3840, 2160, 32, 60}, modes); !ok || m != (Mode{1920, 1080, 32, 60}) {
		t.Fatalf("4K chose %v %v", m, ok)
	}
	if m, ok := ChooseMode(Mode{2560, 1600, 32, 60}, modes); !ok || m.Height != 1200 {
		t.Fatalf("16:10 chose %v %v", m, ok)
	}
	for _, native := range []Mode{{2880, 1920, 32, 60}, {1920, 1080, 32, 60}, {1366, 768, 32, 60}} {
		if m, ok := ChooseMode(native, modes); ok {
			t.Fatalf("%v should keep its mode, chose %v", native, m)
		}
	}
}

func TestChooseDPIPercent(t *testing.T) {
	for _, c := range []struct{ w, h, want int }{
		{1366, 768, 100}, {1536, 864, 100}, {1600, 900, 100}, {1920, 1080, 125}, {1920, 1200, 125},
		{2560, 1440, 150}, {2880, 1800, 175}, {3840, 2160, 250}, {5120, 2880, 250}, {1024, 768, 100},
	} {
		if got := ChooseDPIPercent(c.w, c.h); got != c.want {
			t.Fatalf("%dx%d gave %d%%, want %d%%", c.w, c.h, got, c.want)
		}
	}
	if !reflect.DeepEqual(DPISteps(), []int{100, 125, 150, 175, 200, 225, 250}) {
		t.Fatalf("steps %v", DPISteps())
	}
}

func TestSizes(t *testing.T) {
	got := Sizes([]Mode{{1920, 1080, 32, 60}, {1920, 1080, 32, 30}, {2560, 1600, 32, 60}, {800, 600, 32, 60}, {1920, 1200, 16, 60}, {1920, 1200, 32, 60}})
	if !reflect.DeepEqual(got, []string{"2560x1600", "1920x1200", "1920x1080"}) {
		t.Fatalf("sizes %v", got)
	}
}
