//go:build windows && amd64

package main

import (
	"crypto/sha256"
	"os"
	"path/filepath"
	"strings"
	"testing"

	"golang.org/x/sys/windows/svc"
)

func TestServiceTemplate(t *testing.T) {
	if serviceName != "Orbit5Tun779" || serviceFolder != "Orbit5 Tun Service 7.7.9" || desktopFolder != "Orbit5-7.7.9" {
		t.Fatal("unexpected service version or install path")
	}
	sid := "S-1-5-21-9-8-7-1002"
	digest := strings.Repeat("ab", 32)
	for _, v := range []struct {
		owner, hash string
		allow       bool
	}{
		{sid, digest, true},
		{"S-1-12-1-2-8-9-10", digest, true},
		{"S-1-5-18", digest, false},
		{"S-1-5-32-544", digest, false},
		{"S-1-5-21-9-8-7-1002 extra", digest, false},
		{"[UserSID]", digest, false},
		{sid, strings.Repeat("0", 64), false},
		{sid, strings.ToUpper(digest), false},
		{sid, digest + "0", false},
		{sid, "%APPDATA%", false},
	} {
		if _, ok := installedFor(v.owner, v.hash); ok != v.allow {
			t.Fatal("incorrect access policy")
		}
	}
	v, _ := installedFor(sid, digest)
	for _, args := range [][]string{
		nil, {serviceName}, {serviceName, "123", digest},
		{serviceName, "-5", digest, "dual"}, {serviceName, "15", digest, "bad"},
		{"Other", "123", digest, "trial"}, {serviceName, "3", digest, "dual", "text"},
		{"Orbit4Tun432", "123", digest, "trial"},
		{"Orbit5Tun500", "123", digest, "trial"},
		{"Orbit5Tun501", "123", digest, "trial"},
		{"Orbit5Tun510", "123", digest, "trial"},
		{"Orbit5Tun520", "123", digest, "trial"},
		{"Orbit5Tun521", "123", digest, "trial"},
		{"Orbit5Tun522", "123", digest, "trial"},
		{"Orbit5Tun601", "123", digest, "trial"},
		{"Orbit5Tun600", "123", digest, "trial"},
		{"Orbit5Tun530", "123", digest, "trial"},
		{"Orbit5Tun610", "123", digest, "trial"},
		{"Orbit5Tun620", "123", digest, "trial"},
		{"Orbit5Tun630", "123", digest, "trial"},
		{"Orbit5Tun640", "123", digest, "trial"},
		{"Orbit5Tun650", "123", digest, "trial"},
		{"Orbit5Tun660", "123", digest, "trial"},
		{"Orbit5Tun672", "123", digest, "trial"},
		{"Orbit5Tun673", "123", digest, "trial"},
		{"Orbit5Tun679", "123", digest, "trial"},
		{"Orbit5Tun6710", "123", digest, "trial"},
		{"Orbit5Tun689", "123", digest, "trial"},
		{"Orbit5Tun699", "123", digest, "trial"},
		{"Orbit5Tun6910", "123", digest, "trial"},
		{"Orbit5Tun709", "123", digest, "trial"},
		{"Orbit5Tun719", "123", digest, "trial"},
		{"Orbit5Tun729", "123", digest, "trial"},
		{"Orbit5Tun739", "123", digest, "trial"},
		{"Orbit5Tun749", "123", digest, "trial"},
		{"Orbit5Tun759", "123", digest, "trial"},
		{"Orbit5Tun760", "123", digest, "trial"},
		{"Orbit5Tun769", "123", digest, "trial"},
		{"Orbit5Tun7610", "123", digest, "trial"},
		{"Orbit5Tun7611", "123", digest, "trial"},
		{"Orbit5Tun671", "123", digest, "trial"},
		{"Orbit5Tun670", "123", digest, "trial"},
	} {
		states := make(chan svc.Status, 2)
		if _, code := v.Execute(args, nil, states); code != 87 || len(states) != 1 ||
			(<-states).State != svc.StartPending {
			t.Fatal("invalid service request reached running state")
		}
	}
}

func TestServiceDesktopImage(t *testing.T) {
	dir := filepath.Join(t.TempDir(), "Programs", desktopFolder)
	if err := os.MkdirAll(dir, 0700); err != nil {
		t.Fatal(err)
	}
	file := filepath.Join(dir, "Orbit5.exe")
	data := []byte("synthetic desktop fixture - not an executable")
	good := sha256.Sum256(data)
	if err := os.WriteFile(file, data, 0600); err != nil {
		t.Fatal(err)
	}
	if !desktopDigest(file, good) || desktopDigest(file, sha256.Sum256([]byte("other"))) {
		t.Fatal("incorrect image identity")
	}
	other := filepath.Join(filepath.Dir(dir), "Orbit5-0.0.0")
	if err := os.Mkdir(other, 0700); err != nil {
		t.Fatal(err)
	}
	otherImage := filepath.Join(other, "Orbit5.exe")
	if err := os.WriteFile(otherImage, data, 0600); err != nil {
		t.Fatal(err)
	}
	previous := filepath.Join(filepath.Dir(dir), "Orbit4-4.3.2")
	if err := os.Mkdir(previous, 0700); err != nil {
		t.Fatal(err)
	}
	for _, prior := range []string{
		"Orbit5-5.0.0", "Orbit5-5.0.1", "Orbit5-5.1.0", "Orbit5-5.2.0", "Orbit5-5.2.1", "Orbit5-5.2.2", "Orbit5-5.3.0",
		"Orbit5-6.0.0", "Orbit5-6.0.1", "Orbit5-6.1.0", "Orbit5-6.2.0", "Orbit5-6.3.0", "Orbit5-6.4.0", "Orbit5-6.5.0",
		"Orbit5-6.6.0", "Orbit5-6.7.0", "Orbit5-6.7.1", "Orbit5-6.7.2", "Orbit5-6.7.3", "Orbit5-6.7.9", "Orbit5-6.7.10", "Orbit5-6.8.9", "Orbit5-6.9.9", "Orbit5-7.0.9", "Orbit5-6.9.10", "Orbit5-7.1.9", "Orbit5-7.2.9", "Orbit5-7.3.9", "Orbit5-7.4.9", "Orbit5-7.5.9", "Orbit5-7.6.0", "Orbit5-7.6.9", "Orbit5-7.6.10", "Orbit5-7.6.11",
	} {
		previousPatch := filepath.Join(filepath.Dir(dir), prior)
		if err := os.Mkdir(previousPatch, 0700); err != nil {
			t.Fatal(err)
		}
		candidate := filepath.Join(previousPatch, "Orbit5.exe")
		if err := os.WriteFile(candidate, data, 0600); err != nil {
			t.Fatal(err)
		}
		if desktopDigest(candidate, good) {
			t.Fatal("service accepted a different release directory", prior)
		}
	}
	for _, candidate := range []string{
		filepath.Join(previous, "Orbit4.exe"), filepath.Join(previous, "Orbit5.exe"), filepath.Join(dir, "Orbit4.exe"),
	} {
		if err := os.WriteFile(candidate, data, 0600); err != nil {
			t.Fatal(err)
		}
		if desktopDigest(candidate, good) {
			t.Fatal("a different desktop generation matched the service")
		}
	}
	for _, bad := range []string{
		"Orbit5.exe", "\\\\server\\share\\Programs\\Orbit5-7.7.9\\Orbit5.exe", otherImage,
		file + ":alt", filepath.Join(dir, "other.exe"), file + " ", filepath.Join(filepath.Dir(dir), "Orbit5.exe"),
	} {
		if desktopDigest(bad, good) {
			t.Fatal("unexpected desktop location")
		}
	}
	if err := os.Link(file, filepath.Join(dir, "other.exe")); err == nil && desktopDigest(file, good) {
		t.Fatal("allowed hard link")
	}
}
