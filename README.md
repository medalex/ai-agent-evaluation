# AI agent evaluation

Evaluation of the review agent for the paper "Supporting Physician Awareness with an AI Agent in
Inter-Organizational E-Health Processes". The agent reviews a prescription before it is issued and
returns a review signal: detected issues, the status of each data source, the status of each fact
required by the prescription policy, and the reported outcome. The evaluation checks whether the
signal meets requirements R1–R4 of the paper, and whether the verification procedure detects claims
that independent records do not support (R5).

All patients, records and sources are synthetic. Not medical advice.

## Contents

| Folder | What it holds |
|---|---|
| [docs/](docs) | [Test plan](docs/AI_Agent_Test_Plan.pdf) (PDF) and the catalogue of test cases TC-01 to TC-95 ([Excel](docs/AI_Agent_Test_Cases.xlsx)), with requirements, test sets, traceability matrix, fixture and oracle rules, base patients and decided questions |
| [test-data/](test-data) | Records of each data source per base patient (hospital, Lab A, Lab B, Lab C, PHR), the consents, and the metformin policy |
| [expected/](expected) | Expected review signal (oracle) of each agent test case: fixture, source and fact statuses, issues and outcome |
| [prompts/](prompts) | Agent instructions, the prescription request, tool descriptions, and the instruction variants of the robustness cases |
| [setup/](setup) | Brings the evaluation environment up from a clean state and seeds it from `test-data` |
| [signal/](signal) | The review signal as an RDF graph, its SHACL check, and the comparison with the expected signal, with tests |

## Related repositories

| Repository | Role |
|---|---|
| [ehealth-review-agent](https://github.com/medalex/ehealth-review-agent) | The review agent under test |
| [mfssia-ehealth](https://github.com/medalex/mfssia-ehealth) | MFSSIA: access decisions and their log; the review signal ontology and SHACL shapes in [ontology/](https://github.com/medalex/mfssia-ehealth/tree/main/ontology) |
| [ehealth-hospital-api](https://github.com/medalex/ehealth-hospital-api) | Data source: hospital |
| [ehealth-lab-api](https://github.com/medalex/ehealth-lab-api) | Data sources: Lab A, Lab B and Lab C |
| [ehealth-patient-api](https://github.com/medalex/ehealth-patient-api) | Data source: personal health record (PHR) |
| [ehealth-evm](https://github.com/medalex/ehealth-evm) | EVM service used by MFSSIA |
| [dkg-node](https://github.com/medalex/dkg-node) | Local DKG V10 node that holds the policy and the consents |

## Running

Requirements: Docker and the .NET 10 SDK. Clone the related repositories next to this one, so that
they share one parent folder.

```sh
setup/up.sh                                               # fresh environment, seeded from test-data
dotnet test signal/Eval.Signal.Tests/Eval.Signal.Tests.csproj   # SHACL check, signal graph, oracles
```

`setup/up.sh` describes each step and how to stop the environment.

## Status

Done: test plan and test cases, test data, expected signals of the agent cases, environment setup,
SHACL check and comparison with the expected signal. In progress: the test runner with the fixture of
each case, the verifier, and the results.
