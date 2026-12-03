package main

import (
	"context"
	"testing"
	"time"
)

func TestNativeDiskHealth(t *testing.T) {
	ctx, cancel := context.WithTimeout(context.Background(), 30*time.Second)
	defer cancel()
	disks, err := diskHealth(ctx)
	if err != nil {
		t.Fatal(err)
	}
	for _, d := range disks {
		if !diskName.MatchString(d.ID) || d.SMART == "" {
			t.Fatalf("Invalid health reading for %q", d.ID)
		}
	}
	t.Logf("Read macOS health inventory for %d physical disks", len(disks))
}
