"""Checks an E01 image with libewf (pyewf), independently of GeckoFE's own reader.

Reads every byte through libewf, computes MD5, SHA-1 and SHA-256, compares them with the hashes
stored in the image (and, if given, the expected source hashes), and reports the image's format
and case metadata. The output mimics libewf's ewfverify ("ewfverify: SUCCESS"), so this script
can stand in for it as EWF_VERIFIER in the Go tests.

    python ewfcheck.py [-q] [-d sha256] [--json] [--expect-md5 H] [--expect-sha1 H]
                       [--expect-sha256 H] first-segment.E01

pyewf comes from the libewf-python wheel; set GECKOFE_PYEWF to the folder holding its .pyd if it
is not installed. Exit code 0 when every check passes.
"""

import argparse
import hashlib
import json
import os
import sys

if os.environ.get("GECKOFE_PYEWF"):
    sys.path.insert(0, os.environ["GECKOFE_PYEWF"])
import pyewf  # noqa: E402

HEADERS = ("case_number", "evidence_number", "description", "examiner_name", "notes", "acquiry_date",
           "system_date", "acquiry_software", "acquiry_software_version", "acquiry_operating_system",
           "model", "serial_number")


def check(path, expected):
    segments = pyewf.glob(path)
    handle = pyewf.handle()
    handle.open(segments)
    try:
        digests = {"MD5": hashlib.md5(), "SHA1": hashlib.sha1(), "SHA256": hashlib.sha256()}
        size = handle.get_media_size()
        remaining = size
        while remaining > 0:
            data = handle.read(min(remaining, 1 << 20))
            if not data:
                raise IOError("libewf returned no data with %d bytes still to read" % remaining)
            for digest in digests.values():
                digest.update(data)
            remaining -= len(data)
        calculated = {name: digest.hexdigest() for name, digest in digests.items()}
        stored = {}
        for name in ("MD5", "SHA1", "SHA256"):
            value = handle.get_hash_value(name)
            if value:
                stored[name] = value.lower()
        headers = {}
        for name in HEADERS:
            value = handle.get_header_value(name)
            if value is not None:
                headers[name] = value
        return {
            "segments": len(segments),
            "format": handle.get_format(),
            "media_size": size,
            "bytes_per_sector": handle.get_bytes_per_sector(),
            "chunk_size": handle.get_chunk_size(),
            "compression_method": handle.get_compression_method(),
            "calculated": calculated,
            "stored": stored,
            "headers": headers,
            "problems": [
                "%s stored %s but the data hashes to %s" % (name, stored[name], calculated[name])
                for name in stored if stored[name] != calculated[name]
            ] + [
                "%s expected %s but the data hashes to %s" % (name, value.lower(), calculated[name])
                for name, value in expected.items() if value and value.lower() != calculated[name]
            ] + ([] if stored else ["no hash is stored in the image"]),
        }
    finally:
        handle.close()


def main():
    # Case metadata can hold any Unicode; the Windows console code page cannot.
    sys.stdout.reconfigure(encoding="utf-8", errors="backslashreplace")
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("image")
    parser.add_argument("-q", action="store_true", help="accepted for ewfverify compatibility")
    parser.add_argument("-d", help="accepted for ewfverify compatibility (SHA-256 is always calculated)")
    parser.add_argument("--json", action="store_true", help="print the result as JSON")
    for name in ("md5", "sha1", "sha256"):
        parser.add_argument("--expect-" + name)
    args = parser.parse_args()
    expected = {"MD5": args.expect_md5, "SHA1": args.expect_sha1, "SHA256": args.expect_sha256}
    try:
        result = check(args.image, expected)
    except (IOError, OSError) as error:
        print("ewfverify: FAILURE (%s)" % error)
        return 1
    if args.json:
        print(json.dumps(result, indent=2))
    else:
        print("libewf %s, %d segment(s), %d bytes, %d-byte sectors" % (
            pyewf.get_version(), result["segments"], result["media_size"], result["bytes_per_sector"]))
        for name in ("MD5", "SHA1", "SHA256"):
            if name in result["stored"]:
                print("%s hash stored in file:\t%s" % (name, result["stored"][name]))
            print("%s hash calculated over data:\t%s" % (name, result["calculated"][name]))
        for name, value in result["headers"].items():
            print("%s:\t%s" % (name, value))
        for problem in result["problems"]:
            print("Problem: " + problem)
        print("ewfverify: " + ("FAILURE" if result["problems"] else "SUCCESS"))
    return 1 if result["problems"] else 0


if __name__ == "__main__":
    sys.exit(main())
