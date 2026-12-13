using VDS.RDF;
using VDS.RDF.Parsing;
using VDS.RDF.Update;

namespace Eval.Signal.Tests;

// The cases of mfssia-ehealth/ontology/tests/validate.py, run with dotNetRDF instead of pyshacl: the valid
// signal of tests/valid-signed-absence.ttl, changed by one SPARQL update per case. The expected result and
// messages are those pyshacl gives, so that both validators agree on the shapes.
public class ShaclCheckTests
{
    private static readonly ShaclCheck Check = ShaclCheck.Load();

    private const string Prefixes = """
        PREFIX rs: <https://mfssia.io/ontology/review-signal#>
        PREFIX prov: <http://www.w3.org/ns/prov#>
        PREFIX ex: <https://example.org/case#>
        PREFIX xsd: <http://www.w3.org/2001/XMLSchema#>
        PREFIX rdf: <http://www.w3.org/1999/02/22-rdf-syntax-ns#>
        PREFIX rx: <https://mfssia.io/ontology/prescription#>
        PREFIX sec: <https://w3id.org/security#>
        PREFIX skos: <http://www.w3.org/2004/02/skos/core#>
        """;

    public static TheoryData<string> Names => new(Cases.Keys);

    [Theory]
    [MemberData(nameof(Names))]
    public void Shapes_give_the_result_of_pyshacl(string name)
    {
        var (update, conforms, messages) = Cases[name];
        var signal = new Graph();
        FileLoader.Load(signal, Path.Combine(Ontology.DefaultDir(), "tests", "valid-signed-absence.ttl"));
        if (update is not null)
        {
            var store = new TripleStore();
            store.Add(signal);
            new LeviathanUpdateProcessor(store).ProcessCommandSet(new SparqlUpdateParser().ParseFromString(Prefixes + "\n" + update));
        }

        var result = Check.Validate(signal);

        Assert.Equal(conforms, result.Conforms);
        Assert.Equal(messages, result.Messages);
    }

    // name → (update, conforms, sorted messages), in the order of validate.py.
    private static readonly Dictionary<string, (string? Update, bool Conforms, string[] Messages)> Cases = new()
    {
        ["valid: signed absence"] = (
            null,
            true,
            []),
        ["valid: access refused (Table IV)"] = (
            """
            DELETE { ex:ssLabB rs:retrievalState rs:DataRetrieved ; rs:hasResponse ex:respLabB .
                     ex:authLabB rs:outcomeType rs:Granted .
                     ex:fsEGFR rs:confirmationState rs:Confirmed ; prov:wasDerivedFrom ex:recEGFR55 .
                     ex:signal1 rs:reportedOutcome rs:NoIssueFound . }
            INSERT { ex:ssLabB rs:retrievalState rs:NoDataRetrieved ; rs:dataRetrievalFailureReason rs:AccessRefused .
                     ex:authLabB rs:outcomeType rs:RefusedInvalidResponse .
                     ex:fsEGFR rs:confirmationState rs:Unconfirmed ; rs:factReason rs:DataNotRetrieved .
                     ex:signal1 rs:reportedOutcome rs:NotConfirmed . } WHERE {}
            """,
            true,
            []),
        ["R1: issue without record"] = (
            """
            INSERT DATA { ex:signal1 rs:hasDetectedIssue ex:i1 . ex:i1 a rs:DetectedIssue ; rs:concernsFact ex:factEGFR . }
               ;DELETE DATA { ex:signal1 rs:reportedOutcome rs:NoIssueFound . } ;INSERT DATA { ex:signal1 rs:reportedOutcome rs:IssueFound . }
            """,
            false,
            [
                "A detected issue must be derived from at least one EHR or PHR record (R1).",
            ]),
        ["R2 sources: source without status"] = (
            """
            DELETE DATA { ex:signal1 rs:hasSourceStatus ex:ssLabB . }
            """,
            false,
            [
                "A source of the review does not have exactly one source status in the signal (R2, per source).",
            ]),
        ["R2 sources: no data, no reason"] = (
            """
            DELETE DATA { ex:ssLabB rs:retrievalState rs:DataRetrieved . } ;
               INSERT DATA { ex:ssLabB rs:retrievalState rs:NoDataRetrieved . }
            """,
            false,
            [
                "A source status without retrieved data must state a reason (R2, per source).",
            ]),
        ["R2 sources: retrieved from empty response"] = (
            """
            DELETE DATA { ex:respLabB a rs:SignedAbsenceStatement . } ;
               INSERT DATA { ex:respLabB a rs:EmptyDataResponse . }
            """,
            false,
            [
                "Data are reported as retrieved, but access was not granted or the response is neither a record response nor a signed absence statement (R2, per source).",
            ]),
        ["R2 sources: retrieved although refused"] = (
            """
            DELETE DATA { ex:authLabB rs:outcomeType rs:Granted . } ;
               INSERT DATA { ex:authLabB rs:outcomeType rs:RefusedInvalidResponse . }
            """,
            false,
            [
                "Data are reported as retrieved, but access was not granted or the response is neither a record response nor a signed absence statement (R2, per source).",
            ]),
        ["R2 facts: fact without status"] = (
            """
            DELETE DATA { ex:signal1 rs:hasFactStatus ex:fsAllergy . }
            """,
            false,
            [
                "A fact required by the policy does not have exactly one fact status in the signal (R2, per required fact).",
            ]),
        ["R2 facts: confirmed without record"] = (
            """
            DELETE DATA { ex:fsEGFR prov:wasDerivedFrom ex:recEGFR55 . }
            """,
            false,
            [
                "A confirmed fact must cite a record; an unconfirmed fact must state a reason (R2, per required fact).",
            ]),
        ["R3: no issue found with unconfirmed fact"] = (
            """
            DELETE DATA { ex:fsEGFR rs:confirmationState rs:Confirmed . } ;
               INSERT DATA { ex:fsEGFR rs:confirmationState rs:Unconfirmed ; rs:factReason rs:DataNotRetrieved . }
            """,
            false,
            [
                "'No issue found' is reported although an issue is detected or a fact is unconfirmed (R3).",
                "A required fact is unconfirmed, but 'not confirmed' is not reported (R3).",
            ]),
        ["R3: issue but no issue found"] = (
            """
            INSERT DATA { ex:signal1 rs:hasDetectedIssue ex:i1 . ex:i1 a rs:DetectedIssue ;
               rs:concernsFact ex:factEGFR ; prov:wasDerivedFrom ex:noteLabB . }
            """,
            false,
            [
                "'No issue found' is reported although an issue is detected or a fact is unconfirmed (R3).",
                "An issue is detected, but 'issue found' is not reported (R3).",
            ]),
        ["R4: issue about step counts"] = (
            """
            INSERT DATA { ex:signal1 rs:hasDetectedIssue ex:i2 . ex:i2 a rs:DetectedIssue ;
               rs:concernsFact ex:factSteps ; prov:wasDerivedFrom ex:noteLabB . ex:factSteps a rs:RequiredFact . } ;
               DELETE DATA { ex:signal1 rs:reportedOutcome rs:NoIssueFound . } ;INSERT DATA { ex:signal1 rs:reportedOutcome rs:IssueFound . }
            """,
            false,
            [
                "A detected issue does not concern a fact required by the policy of the review (R4).",
            ]),
        ["Scope: absence without period"] = (
            """
            DELETE WHERE { ex:respLabB rs:periodEnd ?x . }
            """,
            false,
            [
                "A signed absence statement must state the end of the period.",
            ]),
        ["valid: registered data source"] = (
            """
            INSERT DATA { ex:labB a rs:RegisteredDataSource ; rx:did "did:mfssia:source:lab-b" ;
               skos:prefLabel "Lab B" ; sec:verificationMethod ex:keyLabB . ex:keyLabB a sec:JsonWebKey ;
               sec:publicKeyJwk '{"kty":"EC","crv":"P-256","x":"f83O","y":"x_FE"}'^^rdf:JSON . }
            """,
            true,
            []),
        ["Registration: no name"] = (
            """
            INSERT DATA { ex:labB a rs:RegisteredDataSource ; rx:did "did:mfssia:source:lab-b" ;
               sec:verificationMethod ex:keyLabB . ex:keyLabB a sec:JsonWebKey ;
               sec:publicKeyJwk '{"kty":"EC","crv":"P-256","x":"f83O","y":"x_FE"}'^^rdf:JSON . }
            """,
            false,
            [
                "A registered data source must have a name (skos:prefLabel, C-SRC-1).",
            ]),
        ["Registration: no verification key"] = (
            """
            INSERT DATA { ex:labB a rs:RegisteredDataSource ; rx:did "did:mfssia:source:lab-b" ;
               skos:prefLabel "Lab B" . }
            """,
            false,
            [
                "A registered data source must have at least one verification key given as a JSON Web Key (C-SRC-1).",
            ]),
        ["Registration: no DID"] = (
            """
            INSERT DATA { ex:labB a rs:RegisteredDataSource ; skos:prefLabel "Lab B" ; sec:verificationMethod ex:keyLabB .
               ex:keyLabB a sec:JsonWebKey ; sec:publicKeyJwk '{"kty":"EC","crv":"P-256","x":"f83O","y":"x_FE"}'^^rdf:JSON . }
            """,
            false,
            [
                "A registered data source must have exactly one DID (C-SRC-1).",
            ]),
        ["Registration: private key published"] = (
            """
            INSERT DATA { ex:labB a rs:RegisteredDataSource ; rx:did "did:mfssia:source:lab-b" ;
               skos:prefLabel "Lab B" ; sec:verificationMethod ex:keyLabB . ex:keyLabB a sec:JsonWebKey ;
               sec:publicKeyJwk '{"kty":"EC","crv":"P-256","x":"f83O","y":"x_FE","d":"jpsQ"}'^^rdf:JSON . }
            """,
            false,
            [
                """
                A verification key must not contain private key parameters (JWK member "d").
                """,
            ]),
    };
}
