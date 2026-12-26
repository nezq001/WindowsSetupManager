#!/usr/bin/env bash
set -euo pipefail

test "${RUNNER_ENVIRONMENT:-}" = github-hosted
test "$(uname -m)" = x86_64
test -c /dev/kvm
test "$(df -Pk "$RUNNER_TEMP" | awk 'END {print $4}')" -ge 40000000

work="$RUNNER_TEMP/winluma-driver-vm"
out="$RUNNER_TEMP/winluma-driver-vm-evidence"

prepare() {
  mkdir -m 700 "$work"
  mkdir -p "$out" "$work/media/old" "$work/media/new" "$work/tpm"
  sudo -n apt-get update -qq
  sudo -n apt-get install -y --no-install-recommends qemu-system-x86 qemu-utils ovmf swtpm genisoimage p7zip-full python3-pil

  local windows_iso='https://software-static.download.prss.microsoft.com/dbazure/888969d5-f34g-4e03-ac9d-1f9786c66749/26100.1742.240906-0331.ge_release_svc_refresh_CLIENT_LTSC_EVAL_x64FRE_en-us.iso'
  local virtio='https://fedorapeople.org/groups/virt/virtio-win/direct-downloads/archive-virtio'
  fetch "$windows_iso" "$work/windows.iso" & local iso_pid=$!
  if [[ "${MODE:-}" == clean || "${MODE:-}" == upgrade ]]; then
    cp "$RUNNER_TEMP/candidate"/WindowsSetupManager-{Setup-x64.exe,Portable-x64.zip} "$work/"
    cp tests/driver-vm/published.ps1 "$work/media/"
    if [[ "$MODE" == upgrade ]]; then cp tests/driver-vm/previous.exe "$work/media/"; fi
    sed -n '1p;4,5p' tests/driver-vm/media-sha256.txt > "$out/media-sha256.txt"
    wait "$iso_pid"
    (cd "$work" && sha256sum -c "$out/media-sha256.txt")
  elif [[ "${WINLUMA_UPDATE_VM:-}" == true ]]; then
    local base='https://github.com/nezq001/Winluma/releases/download/v1.1.0'
    fetch "$base/WindowsSetupManager-Setup-x64.exe" "$work/WindowsSetupManager-Setup-x64.exe"
    fetch "$base/WindowsSetupManager-Portable-x64.zip" "$work/WindowsSetupManager-Portable-x64.zip"
    fetch 'https://github.com/jrsoftware/issrc/releases/download/is-6_7_4/innosetup-6.7.4.exe' "$work/inno.exe"
    sed -n '1p;4,5p' tests/driver-vm/media-sha256.txt > "$out/media-sha256.txt"
    echo 'a549929319f9120716677c685535ca4671e4b937b5fdc87e2585f32d8eb30e8c  inno.exe' >> "$out/media-sha256.txt"
    wait "$iso_pid"
    (cd "$work" && sha256sum -c "$out/media-sha256.txt")
    mv "$work/inno.exe" "$work/media/"
    git archive --format=zip -o "$work/media/source.zip" HEAD -- core engine ui broker updater branding packaging build.ps1 LICENSE README.md README.en.md
    cp tests/driver-vm/update*.ps1 "$work/media/"
  else
  fetch "$virtio/virtio-win-0.1.285-1/virtio-win-0.1.285.iso" "$work/old.iso" & local old_pid=$!
  fetch "$virtio/virtio-win-0.1.302-1/virtio-win-0.1.302.iso" "$work/new.iso" & local new_pid=$!
  local release='https://github.com/nezq001/Winluma/releases/download/v1.1.0'
  if [[ "$WINLUMA_TEST_SOURCE" == true ]]; then
    cp "$RUNNER_TEMP/candidate"/Winluma-{Setup-x64.exe,Portable-x64.zip} "$work/"
    cp tests/driver-vm/driver-ui.ps1 "$work/media/"
    head -n 3 tests/driver-vm/media-sha256.txt > "$out/media-sha256.txt"
    tr -d '\r' < "$RUNNER_TEMP/candidate/SHA256SUMS.txt" >> "$out/media-sha256.txt"
  else
    fetch "$release/WindowsSetupManager-Setup-x64.exe" "$work/WindowsSetupManager-Setup-x64.exe"
    fetch "$release/WindowsSetupManager-Portable-x64.zip" "$work/WindowsSetupManager-Portable-x64.zip"
    cp tests/driver-vm/media-sha256.txt "$out/"
  fi
  local pid
  for pid in "$iso_pid" "$old_pid" "$new_pid"; do wait "$pid"; done
  (cd "$work" && sha256sum -c "$out/media-sha256.txt")
  fi
  if [[ -f "$work/Winluma-Setup-x64.exe" ]]; then
    mv "$work/Winluma-Setup-x64.exe" "$work/WindowsSetupManager-Setup-x64.exe"
    mv "$work/Winluma-Portable-x64.zip" "$work/WindowsSetupManager-Portable-x64.zip"
  fi
  mv "$work/WindowsSetupManager-Setup-x64.exe" "$work/media/Winluma-Setup.exe"
  mv "$work/WindowsSetupManager-Portable-x64.zip" "$work/media/portable.zip"
  local bundle
  if [[ -f "$work/old.iso" ]]; then
  for bundle in old new; do
    7z e -ssc- -y -bd "$work/$bundle.iso" 'NetKVM/w11/amd64/*' "-o$work/media/$bundle"
    test -s "$work/media/$bundle/netkvm.inf"
    test -s "$work/media/$bundle/netkvm.cat"
    rm "$work/$bundle.iso"
  done
  fi
  cp tests/driver-vm/{Autounattend.xml,guest.ps1,LabDialog.cs,desktop.ps1} tests/driver-lab-evidence.ps1 "$work/media/"
  sed 's/\r\?$/\r/' tests/driver-vm/winluma-lab-bootstrap.cmd >"$work/media/winluma-lab-bootstrap.cmd"
  if [[ "${WINLUMA_DISCOVERY:-}" == true ]]; then
    cp tests/driver-vm/discovery.ps1 "$work/media/"
    if [[ "${WINLUMA_CANDIDATE:-}" =~ ^12[12]$ ]]; then
      if [[ "$WINLUMA_CANDIDATE" == 122 ]]; then touch "$work/media/patch122.txt"; fi
      cp "$RUNNER_TEMP/candidate/SHA256SUMS.txt" "$work/media/candidate.txt"
      if [[ "${SCENARIO:-}" == upgrade ]]; then cp "$RUNNER_TEMP/previous.exe" "$work/media/"; fi
    fi
  fi
  if [[ "${WINLUMA_TWEAK_VM:-}" == true ]]; then cp tests/driver-vm/tweaks-ui.ps1 "$work/media/"; fi
  genisoimage -quiet -input-charset utf-8 -J -joliet-long -r -V WINLUMA_LAB -o "$work/lab.iso" "$work/media"
}

fetch() {
  curl --proto '=https' --proto-redir '=https' --fail --silent --show-error --location --retry 2 --connect-timeout 15 --speed-limit 100000 --speed-time 45 -o "$2" "$1"
  echo "Downloaded $(basename "$2") ($(stat -c %s "$2") bytes)"
}

case "$1" in
  prepare) prepare; exit ;;
  accept) test -s "$work/windows.iso" && test -s "$work/lab.iso" ;;
  *) echo 'Expected prepare or accept.' >&2; exit 2 ;;
esac

qemu-img create -q -f qcow2 "$work/windows.qcow2" 70G
cp /usr/share/OVMF/OVMF_VARS_4M.ms.fd "$work/vars.fd"
swtpm socket --tpm2 --tpmstate "dir=$work/tpm" --ctrl "type=unixio,path=$work/tpm.sock" --daemon
secondary=(-netdev user,id=lab1,restrict=on -device virtio-net-pci,netdev=lab1,disable-legacy=on,mac=52:54:00:7a:01:02)
network=(user,id=lab0,restrict=on)
if [[ -f "$work/media/discovery.ps1" && ! -f "$work/media/previous.exe" ]]; then
  # Only the release discovery guest needs outbound HTTPS. No host forwarding.
  network=(user,id=lab0,ipv6=off)
  # A second, offline NIC on the same subnet can win the default route.
  secondary=()
fi
sudo -n qemu-system-x86_64 \
  -enable-kvm -machine q35,smm=on -cpu host -smp 4 -m 8192 \
  -global driver=cfi.pflash01,property=secure,value=on \
  -drive if=pflash,format=raw,readonly=on,file=/usr/share/OVMF/OVMF_CODE_4M.ms.fd \
  -drive "if=pflash,format=raw,file=$work/vars.fd" \
  -chardev "socket,id=chrtpm,path=$work/tpm.sock" -tpmdev emulator,id=tpm0,chardev=chrtpm -device tpm-crb,tpmdev=tpm0 \
  -smbios 'type=1,manufacturer=Winluma Lab,product=Disposable driver VM' \
  -uuid "$(cat /proc/sys/kernel/random/uuid)" \
  -drive "if=ide,format=qcow2,file=$work/windows.qcow2" \
  -drive "if=ide,media=cdrom,readonly=on,format=raw,file=$work/windows.iso" \
  -drive "if=ide,media=cdrom,readonly=on,format=raw,file=$work/lab.iso" \
  -boot order=c,once=d -display none \
  -netdev "${network[@]}" -device virtio-net-pci,netdev=lab0,disable-legacy=on,mac=52:54:00:7a:01:01 \
  "${secondary[@]}" \
  -qmp "unix:$work/qmp.sock,server=on,wait=off" -serial "file:$out/guest.log" \
  >"$out/qemu.log" 2>&1 &
qemu_pid=$!

snapshot() {
  sudo -n python3 - "$work/qmp.sock" "$work/screen.ppm" "$out/last-screen.png" <<'PY' || true
import json
import socket
import sys
from PIL import Image

endpoint, ppm, png = sys.argv[1:]
with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as client:
    client.settimeout(5)
    client.connect(endpoint)
    channel = client.makefile("rwb")
    channel.readline()
    for command in ({'execute': 'qmp_capabilities'}, {'execute': 'screendump', 'arguments': {'filename': ppm}}):
        channel.write(json.dumps(command).encode() + b"\n")
        channel.flush()
        while True:
            line = channel.readline()
            if not line:
                raise OSError("QMP connection closed")
            response = json.loads(line)
            if "error" in response:
                raise OSError(str(response["error"]))
            if "return" in response:
                break
Image.open(ppm).save(png)
PY
}
finish() {
  if sudo -n kill -0 "$qemu_pid" 2>/dev/null; then
    snapshot
    sudo -n python3 - "$work/qmp.sock" <<'PY' || true
import socket
import sys
with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as client:
    client.settimeout(3)
    client.connect(sys.argv[1])
    client.sendall(b'{"execute":"qmp_capabilities"}\n{"execute":"quit"}\n')
PY
  fi
  tail -n 50 "$out/qemu.log" || true
}
trap finish EXIT

# The Microsoft boot image can ask for a key once, before Windows Setup starts.
sudo -n python3 - "$work/qmp.sock" <<'PY'
import json
import socket
import sys
import time

with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as client:
    client.settimeout(5)
    for attempt in range(20):
        try:
            client.connect(sys.argv[1])
            break
        except OSError:
            if attempt == 19:
                raise
            time.sleep(1)
    channel = client.makefile("rwb")
    channel.readline()
    for command in [{"execute": "qmp_capabilities"}] + [
        {"execute": "send-key", "arguments": {"keys": [{"type": "qcode", "data": "spc"}]}}
    ] * 25:
        channel.write(json.dumps(command).encode() + b"\n")
        channel.flush()
        while True:
            response = json.loads(channel.readline())
            if "error" in response:
                raise OSError(str(response["error"]))
            if "return" in response:
                break
        time.sleep(1)
PY

expected=BATCH-REBOOT-ROLLBACK
if [[ -f "$work/media/driver-ui.ps1" ]]; then expected=UI-BATCH-REBOOT-ROLLBACK; fi
if [[ -f "$work/media/tweaks-ui.ps1" ]]; then expected=TWEAK-UI; fi
if [[ -f "$work/media/discovery.ps1" ]]; then expected=DISCOVERY-120; fi
if [[ -f "$work/media/published.ps1" ]]; then expected=PUBLISHED-110-$MODE; fi
if [[ "${WINLUMA_UPDATE_VM:-}" == true ]]; then expected=SIGNED-UPDATE-ROLLBACK; fi
attempts=225
if [[ -f "$work/media/discovery.ps1" ]]; then attempts=500; fi
if [[ -f "$work/media/candidate.txt" ]]; then
  expected=DISCOVERY-$WINLUMA_CANDIDATE
  if [[ -f "$work/media/previous.exe" ]]; then expected=UPGRADE-$WINLUMA_CANDIDATE; fi
fi
for ((attempt=0; attempt<attempts; attempt++)); do
  if [[ -f "$out/guest.log" ]]; then
    grep -a -qF 'WINLUMA-LAB FAIL' "$out/guest.log" && { cat "$out/guest.log"; exit 1; }
    if grep -a -qF "WINLUMA-LAB PASS $expected" "$out/guest.log"; then
      cat "$out/guest.log"
      exit 0
    fi
  fi
  if ! sudo -n kill -0 "$qemu_pid" 2>/dev/null; then
    cat "$out/guest.log" 2>/dev/null || true
    echo "The guest stopped before completing driver acceptance." >&2
    exit 1
  fi
  if ((attempt == 36)) && [[ "${WINLUMA_EARLY_DIAGNOSTICS:-}" == true ]]; then
    if ! grep -aEq 'BOOTSTRAP registered|WINDOWS Windows 11' "$out/guest.log"; then
      echo 'No Windows lab marker after six minutes. Collecting an early startup screen.' >&2
      cat "$out/guest.log" 2>/dev/null || true
      exit 1
    fi
  fi
  if ((attempt % 6 == 0)); then
    echo "Guest elapsed: $((attempt * 10))s"
    [[ ! -f "$out/guest.log" ]] || tail -n 10 "$out/guest.log"
  fi
  sleep 10
done
echo 'Timed out before the guest completed driver acceptance.' >&2
exit 1
