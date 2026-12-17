"""Provision the frame's LAN Wi-Fi through its DEBUG/TTL COM port.

Run with the ESP-IDF Python environment, after closing the serial monitor:
    python tools/wifi_setup.py --port COM4
"""

import argparse
import getpass
import re
import time

import serial


def wait_for(port: serial.Serial, marker: bytes, seconds: float) -> bytes:
    deadline = time.monotonic() + seconds
    received = bytearray()
    while time.monotonic() < deadline:
        chunk = port.read(1024)
        if chunk:
            received.extend(chunk)
            if marker in received:
                return bytes(received)
            if b"WIFI ERROR " in received:
                raise RuntimeError(received.decode("utf-8", "replace")[-160:])
            if len(received) > 8192:
                del received[:-4096]
    raise TimeoutError(f"No response containing {marker.decode()!r} on {port.port}")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--port", default="COM4", help="DEBUG/TTL port (default: COM4)")
    parser.add_argument("--check", action="store_true", help="check serial setup without credentials")
    args = parser.parse_args()

    port = serial.Serial(port=None, baudrate=115200, timeout=0.2)
    port.port = args.port
    port.dtr = False
    port.rts = False
    port.open()
    try:
        print(f"Waiting for the frame on {args.port}...")
        for _ in range(20):
            port.write(b"WIFI PING\n")
            try:
                wait_for(port, b"WIFI READY", 1.0)
                break
            except TimeoutError:
                pass
        else:
            raise TimeoutError("The frame did not answer. Check COM port and power.")
        if args.check:
            print("Serial provisioning is ready.")
            return

        ssid = input("LAN Wi-Fi name (SSID): ").encode("utf-8")
        password = getpass.getpass("LAN Wi-Fi password (hidden): ").encode("utf-8")
        if not 1 <= len(ssid) <= 32 or b"\x00" in ssid:
            raise ValueError("SSID must be 1–32 UTF-8 bytes without NUL.")
        if (password and not 8 <= len(password) <= 63) or b"\x00" in password:
            raise ValueError("Password must be empty or 8–63 UTF-8 bytes without NUL.")
        port.reset_input_buffer()
        port.write(b"WIFI SET " + ssid.hex().encode() + b":" + password.hex().encode() + b"\n")
        wait_for(port, b"WIFI SAVED", 10.0)
        print("Credentials saved on the frame. Waiting for its LAN IP...")
        output = wait_for(port, b"LAN Wi-Fi connected, IP=", 120.0)
        match = re.search(rb"LAN Wi-Fi connected, IP=(\d+\.\d+\.\d+\.\d+)", output)
        if match:
            print("Frame IP:", match.group(1).decode())
        else:
            print("Connected; check the serial log for its IP.")
    finally:
        port.close()


if __name__ == "__main__":
    main()
