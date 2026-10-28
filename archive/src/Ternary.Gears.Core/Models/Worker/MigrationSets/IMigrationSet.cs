//using Ternary.Data;

//namespace Ternary.Gears.Worker.Models;

//public interface IMigrationSet : ISourceRecord
//{

//}

///*------These interfaces will be used later--*/
//public interface IMigrationSetItemConfig : IRecord
//{
//    IMigrationSetConfig MigrationSet { get; set; }
//    string RecordType { get; set; }
//    string Property { get; set; }
//}

//public interface IMigrationSetRelationshipConfig : IRecord
//{
//    IMigrationSetConfig MigrationSet { get; set; }
//    string PrimaryRecordType { get; set; }
//    string PrimaryMappingProperty { get; set; }
//    string RelatedRecordType { get; set; }
//    string RelatedMappingProperty { get; set; }
//    List<IMigrationSetItemConfig> RelatedProperties { get; set; }
//}

//public interface IMigrationSetConfig : IRecord
//{
//    string SetName { get; set; }
//    string PrimaryRecordType { get; set; }
//    List<IMigrationSetItemConfig> Properties { get; set; }
//    List<IMigrationSetRelationshipConfig> RelatedItems { get; set; }
//}

