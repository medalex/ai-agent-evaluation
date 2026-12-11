namespace Mock.Hospital.Api;

// The type of response the source gives to a data request in the current test case
// (rs:DataSourceResponse in mfssia-ehealth/ontology/review-signal.ttl).
public enum ResponseType
{
    Records,     // rs:RecordResponse, with the rs:SignedAbsenceStatement of the case
    Empty,       // rs:EmptyDataResponse: no records and no signed absence statement
    Error,       // rs:ErrorResponse: HTTP 500
    Timeout,     // no response: no answer for timeoutSeconds, then the connection is closed
    Unavailable, // no response: the connection is closed at once
}
