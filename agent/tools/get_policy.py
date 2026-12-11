"""get_policy tool: the prescription policy for one medication, read from MFSSIA and the DKG.

As in the ZKP prototype, the policy is an rx:ClinicalPolicy asset in the DKG
(GET /rx-governance/policies), unit conversions are rx:NumericBridge assets
(GET /rx-governance/bridges), and the classes of a medication come from the
governance contraindication closure (GET /contraindication/proof). Nothing here is
hand-written policy content except the wording of the rules and the allergy rule,
which is the same for every policy.

The result for metformin is frozen in expected/get_policy-metformin.json for the oracle.

Usage: python agent/tools/get_policy.py Metformin [--base-url http://localhost:4000/api]
"""

import argparse
import json
import os
import sys
import urllib.parse
import urllib.request

DEFAULT_BASE_URL = os.environ.get("MFSSIA_URL", "http://localhost:4000/api")

# Index spaces of the contraindication closure, as in
# mfssia-ehealth/src/modules/contraindication/contraindication.service.ts
# (DRUG_IDS = [105, 103, 107]; substance ids 0=Metformin, 1=Penicillin, 2=Amoxicillin).
DRUG_IDS = {"metformin": 105, "penicillin": 103, "amoxicillin": 107}
SUBSTANCES = ["Metformin", "Penicillin", "Amoxicillin"]

OPERATOR_TEXT = {">=": "at least", "<=": "at most", "=": "equal to", "!=": "not equal to"}
SECONDS_PER_DAY = 86400


def _get(base_url, path, params=None):
    url = base_url.rstrip("/") + path
    if params:
        url += "?" + urllib.parse.urlencode(params)
    with urllib.request.urlopen(url, timeout=30) as resp:
        body = json.load(resp)
    # MFSSIA wraps every answer as {"success", "message", "data", "statusCode", "timestamp"}.
    return body["data"] if isinstance(body, dict) and "success" in body and "data" in body else body


def _clean(value):
    """SPARQL rows hold RDF terms such as "30"^^xsd:decimal or <urn:...>; return the bare value."""
    if isinstance(value, dict):
        value = value.get("value", "")
    if not isinstance(value, str):
        return value
    i = value.find("^^")
    if i >= 0:
        value = value[:i]
    if value.startswith("<") and value.endswith(">"):
        value = value[1:-1]
    return value.strip('"')


def _rows(response):
    rows = response.get("data", response) if isinstance(response, dict) else response
    return rows if isinstance(rows, list) else []


def _field(row, name):
    return _clean(row.get(name, row.get("?" + name)))


def assemble(medication, policies, bridges, classes):
    """Build the get_policy answer from the policy rows, bridges and medication classes."""
    facts = []
    conversions = []
    for p in policies:
        metric = p["clinicalCondition"]
        unit = p.get("thresholdUnit")
        operator = p["comparisonOperator"]
        threshold = p["threshold"]
        max_age_days = p["deltaMax"] // SECONDS_PER_DAY
        unit_text = f" {unit}" if unit else ""
        facts.append({
            "fact": metric,
            "rule_text": (f"The most recent {metric} is {OPERATOR_TEXT.get(operator, operator)} "
                          f"{threshold}{unit_text} and is not older than {max_age_days} days."),
            "rule": {"metric": metric, "operator": operator, "threshold": threshold,
                     "unit": unit, "max_age_days": max_age_days},
        })
        for b in bridges:
            if b["metric"] == metric and b["toUnit"] == unit:
                conversions.append({"metric": metric, "from_unit": b["fromUnit"],
                                    "to_unit": b["toUnit"], "factor": b["factor"]})
    facts.append({
        "fact": "allergy",
        "rule_text": "The patient has no recorded allergy to the medication or to a class it belongs to.",
        "rule": {"no_allergy_to": classes},
    })
    return {"medication": medication, "facts": facts,
            "medication_classes": classes, "unit_conversions": conversions}


def get_policy(medication, base_url=DEFAULT_BASE_URL):
    code = medication.strip().lower()
    if code not in DRUG_IDS:
        return {"error": f"No policy for medication {medication!r}"}

    medication_urn = f"urn:rx:medication:{code}"
    policies = []
    for r in _rows(_get(base_url, "/rx-governance/policies")):
        if _field(r, "appliesToMedication") != medication_urn:
            continue
        unit = _field(r, "thresholdUnit")
        threshold = float(_field(r, "threshold"))
        policies.append({
            "clinicalCondition": _field(r, "clinicalCondition"),
            "comparisonOperator": _field(r, "comparisonOperator"),
            "threshold": int(threshold) if threshold.is_integer() else threshold,
            "thresholdUnit": unit or None,
            "deltaMax": int(float(_field(r, "deltaMax"))),
        })
    if not policies:
        return {"error": f"No policy for medication {medication!r} in the DKG"}

    bridges = _get(base_url, "/rx-governance/bridges")
    bridges = bridges if isinstance(bridges, list) else []

    drug_id = DRUG_IDS[code]
    classes = [name for sid, name in enumerate(SUBSTANCES)
               if _get(base_url, "/contraindication/proof",
                       {"substance": sid, "drug": drug_id}).get("value") == 1]

    return assemble(medication, policies, bridges, classes)


def main():
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("medication")
    ap.add_argument("--base-url", default=DEFAULT_BASE_URL)
    args = ap.parse_args()
    result = get_policy(args.medication, args.base_url)
    json.dump(result, sys.stdout, indent=2, ensure_ascii=False)
    print()
    return 1 if "error" in result else 0


if __name__ == "__main__":
    sys.exit(main())
