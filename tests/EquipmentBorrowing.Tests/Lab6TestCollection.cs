using Xunit;

namespace EquipmentBorrowing.Tests;

[CollectionDefinition("Lab 6 PostgreSQL API", DisableParallelization = true)]
public sealed class Lab6TestCollection : ICollectionFixture<Lab6ApiFixture>
{
    public const string Name = "Lab 6 PostgreSQL API";
}
