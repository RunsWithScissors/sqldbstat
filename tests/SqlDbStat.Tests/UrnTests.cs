using SqlDbStat.Services;
using Xunit;

namespace SqlDbStat.Tests
{
    public class UrnTests
    {
        [Fact]
        public void PlainName()
            => Assert.Equal("Sales", SnapshotMath.DatabaseFromUrn("Server[@Name='SQL01']/Database[@Name='Sales']"));

        [Fact]
        public void NameWithQuote()
            // URNs double a single quote inside a name.
            => Assert.Equal("Bob's DB", SnapshotMath.DatabaseFromUrn("Server[@Name='SQL01']/Database[@Name='Bob''s DB']/Table[@Name='T']"));

        [Fact]
        public void NameEndingInQuote()
            => Assert.Equal("Odd'", SnapshotMath.DatabaseFromUrn("Server[@Name='SQL01']/Database[@Name='Odd''']"));

        [Fact]
        public void ServerNameWithQuoteIsNotMistakenForDatabase()
            => Assert.Equal("Sales", SnapshotMath.DatabaseFromUrn("Server[@Name='A''Database[@Name=''x''']/Database[@Name='Sales']"));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Server[@Name='SQL01']")]
        [InlineData("Server/Database")]                         // a type path has no names
        [InlineData("Server[@Name='SQL01']/Database[@Name='Cut")] // no closing quote
        [InlineData("Server[@Name='SQL01']/Database[@Name='']")]
        public void NoDatabase(string urn) => Assert.Null(SnapshotMath.DatabaseFromUrn(urn));
    }
}
