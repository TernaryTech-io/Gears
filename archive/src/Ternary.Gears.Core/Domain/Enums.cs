namespace Ternary.Gears;
public enum SourceType
{
    Record,
    File,
    RecordAndFile,
    None
}
public enum MigrationStatus : long
{
    NotReady = -1,
    Ignore = 0,
    ReadyForMapping = 10,
    MappingInProgress = 11,
    MappingReview = 13,
    ReadyForTransform = 20,
    TransFormInProgress = 21,
    TransformReview = 23,
    ReadyForValidation = 30,
    ValidationInProgress = 31,
    ValidationReview = 33,
    ReadyForImport = 40,
    ImportInProgress = 41,
    ImportReview = 43,
    ReadyForCorrection = 50,
    CorrectionInProgress = 51,
    CorrectionReview = 53,
    Faulted = 60,
    PendingVerify = 70,
    VerifyInProgress = 71,
    Verified = 100
}
public enum ProcessStatus : long
{
    ManualTrigger = -3,
    Delay = -2,
    NotStarted = -1,
    Processing = 0,
    Skipped = 2,
    Incomplete = 3,
    Cancelled = 5,
    Error = 6,
    Completed = 7
}
public enum BatchProcessStatus : long
{
    NotStarted = -1,
    Processing = 0,
    Incomplete = 3,
    Cancelled = 4,
    Error = 6,
    Completed = 7,
}
public enum ReviewStatus : long
{
    PendingApproval,
    PendingReview,
    PendingCorrection,
    Hold,
    Resolved
}
