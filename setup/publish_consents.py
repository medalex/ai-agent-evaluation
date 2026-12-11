"""Publish the base data-sharing consents (test-data/patient/data.yaml) into the DKG through MFSSIA.

One rx:DataSharingConsent per patient and custodian, via POST /consents/publish. The dates are
fixed, so publishing again writes the same content, which MFSSIA skips. The script then runs the
MFSSIA access check (POST /physician-access/check, run id "setup") for the physician of
test-data/hospital/data.yaml on every patient and custodian, and waits until access is granted
everywhere: the base state of the cases. Needs PyYAML.

Usage: python setup/publish_consents.py [--base-url http://localhost:4000/api]
"""

import argparse
import json
import os
import sys
import time
import urllib.request
from pathlib import Path

import yaml

TEST_DATA = Path(__file__).resolve().parent.parent / "test-data"
DEFAULT_BASE_URL = os.environ.get("MFSSIA_URL", "http://localhost:4000/api")
GRANTED_AT = "2026-01-01T00:00:00.000Z"
VALID_UNTIL = "2126-01-01T00:00:00.000Z"


def _post(url, body):
    req = urllib.request.Request(url, data=json.dumps(body).encode(), method="POST",
                                 headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=120) as resp:
        res = json.load(resp)
    # MFSSIA wraps every answer as {"success", "message", "data", "statusCode", "timestamp"}.
    return res["data"] if isinstance(res, dict) and "success" in res and "data" in res else res


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--base-url", default=DEFAULT_BASE_URL)
    ap.add_argument("--timeout", type=int, default=120, help="seconds to wait until access is granted")
    args = ap.parse_args()
    base_url = args.base_url.rstrip("/")

    patients = yaml.safe_load((TEST_DATA / "patient" / "data.yaml").read_text())["patients"]
    physician = yaml.safe_load((TEST_DATA / "hospital" / "data.yaml").read_text())["physician"]

    pairs = []
    for patient_id, patient in patients.items():
        consent = patient["consent"]
        for custodian in consent["custodians"]:
            res = _post(base_url + "/consents/publish", {
                "consentId": f"{patient_id}-{custodian}",
                "patientId": patient_id,
                "organizationId": consent["organization"],
                "custodianId": custodian,
                "grantedAt": GRANTED_AT,
                "validUntil": VALID_UNTIL,
            })
            print(f"Consent {patient_id} -> {custodian} for {consent['organization']}: UAL={res.get('UAL')}")
            pairs.append((patient_id, custodian))

    deadline = time.time() + args.timeout
    pending = pairs
    while pending:
        refused = []
        for patient_id, custodian in pending:
            d = _post(base_url + "/physician-access/check", {
                "doctorId": physician["id"], "patientId": patient_id,
                "custodianId": custodian, "runId": "setup",
            })
            if not d.get("access"):
                refused.append((patient_id, custodian, d.get("reason")))
        if not refused:
            break
        if time.time() >= deadline:
            for patient_id, custodian, reason in refused:
                print(f"Access refused: {patient_id} -> {custodian}: {reason}", file=sys.stderr)
            return 1
        pending = [(p, c) for p, c, _ in refused]
        time.sleep(5)
    print(f"Access granted for {physician['name']} on all {len(pairs)} patient-custodian pairs")
    return 0


if __name__ == "__main__":
    sys.exit(main())
