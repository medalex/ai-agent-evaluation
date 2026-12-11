"""Publish the metformin policy (test-data/policy/metformin-policy.json) into the DKG through MFSSIA.

Run once after `docker compose up` of a fresh environment. The policy is published as an
rx:ClinicalPolicy asset via POST /rx-governance/policies?direct=true, the setup (genesis) path
of MFSSIA that skips the DAO vote. If a policy with the same code is already in the DKG it is
not published again. The script then waits until the policy can be read back.

Usage: python setup/publish_policy.py [--base-url http://localhost:4000/api]
"""

import argparse
import json
import os
import sys
import time
import urllib.request
from pathlib import Path

POLICY_FILE = Path(__file__).resolve().parent.parent / "test-data" / "policy" / "metformin-policy.json"
DEFAULT_BASE_URL = os.environ.get("MFSSIA_URL", "http://localhost:4000/api")


def _request(url, body=None):
    data = None if body is None else json.dumps(body).encode()
    req = urllib.request.Request(url, data=data, method="GET" if body is None else "POST",
                                 headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=120) as resp:
        body = json.load(resp)
    # MFSSIA wraps every answer as {"success", "message", "data", "statusCode", "timestamp"}.
    return body["data"] if isinstance(body, dict) and "success" in body and "data" in body else body


def _policy_ids(base_url):
    res = _request(base_url + "/rx-governance/policies")
    rows = res.get("data", res) if isinstance(res, dict) else res
    ids = set()
    for r in rows if isinstance(rows, list) else []:
        raw = r.get("id", r.get("?id"))
        raw = raw.get("value") if isinstance(raw, dict) else raw
        if isinstance(raw, str):
            ids.add(raw.strip("<>"))
    return ids


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--base-url", default=DEFAULT_BASE_URL)
    ap.add_argument("--timeout", type=int, default=120, help="seconds to wait for the policy to be readable")
    args = ap.parse_args()
    base_url = args.base_url.rstrip("/")

    policy = json.loads(POLICY_FILE.read_text())
    policy_id = f"urn:rx:policy:{policy['code']}"

    if policy_id in _policy_ids(base_url):
        print(f"{policy_id} already in the DKG")
        return 0

    res = _request(base_url + "/rx-governance/policies?direct=true", policy)
    print(f"Published {policy_id}: UAL={res.get('UAL')}")

    deadline = time.time() + args.timeout
    while time.time() < deadline:
        if policy_id in _policy_ids(base_url):
            print(f"{policy_id} readable from the DKG")
            return 0
        time.sleep(5)
    print(f"{policy_id} not readable from the DKG after {args.timeout} s", file=sys.stderr)
    return 1


if __name__ == "__main__":
    sys.exit(main())
