using App.Modules.Charities.API.V1;
using App.Modules.Charities.Data;
using App.StartUp.Database;
using CSharp_Result;
using Domain.Charity;
using IntTest.Penalty;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntTest.Charity;

// Charity search pages in a stable order (name, then Id), so the app's pages never repeat or miss
// a charity and the same query returns the same list. Real Postgres (PENALTY_TEST_DB).
public class CharitySearchIntegrationTests : IAsyncLifetime
{
  private const string SkipReason = "PENALTY_TEST_DB not set; skipping DB-backed charity search tests.";
  private readonly string? _conn = TestDb.Scope(Environment.GetEnvironmentVariable("PENALTY_TEST_DB"), nameof(CharitySearchIntegrationTests));
  private MainDbContext _db = null!;
  private IAsyncDisposable? _owned;

  public async Task InitializeAsync()
  {
    if (_conn == null) return;
    _db = PenaltyIntegrationTests.NewContext(_conn);
    _owned = await TestDb.CreateAsync(_conn);
  }

  public async Task DisposeAsync()
  {
    if (_conn == null) return;
    if (_owned != null) await _owned.DisposeAsync();
    await _db.DisposeAsync();
  }

  private CharityRepository Repo() => new(_db, NullLogger<CharityRepository>.Instance);

  private async Task<List<Guid>> Page(string name, int limit, int skip) =>
    (await Repo().Search(new CharitySearch { Name = name, Limit = limit, Skip = skip })).Get().Select(c => c.Id).ToList();

  [SkippableFact]
  public async Task Search_PagesByNameThenId_WithoutRepeatsOrGaps()
  {
    Skip.If(_conn == null, SkipReason);
    var prefix = $"Zz{Guid.NewGuid():N}"[..12];
    // Three names, some shared, so the Id tie-break decides part of the order.
    var charities = new[] { "c", "a", "b", "a", "c", "a", "b" }
      .Select(suffix => (Id: Guid.NewGuid(), Name: $"{prefix} {suffix}"))
      .ToList();
    // Postgres orders uuids by their text form, not by .NET's Guid comparison.
    var expected = charities
      .OrderBy(c => c.Name, StringComparer.Ordinal)
      .ThenBy(c => c.Id.ToString(), StringComparer.Ordinal)
      .Select(c => c.Id)
      .ToList();
    // Inserted in reverse of the expected order, so an unordered query returns them differently.
    foreach (var id in Enumerable.Reverse(expected))
    {
      _db.Charities.Add(new CharityData { Id = id, Name = charities.Single(c => c.Id == id).Name });
      await _db.SaveChangesAsync();
    }

    var pages = new List<Guid>();
    for (var skip = 0; skip < expected.Count; skip += 3) pages.AddRange(await Page(prefix, 3, skip));

    pages.Should().Equal(expected);
    (await Page(prefix, 51, 0)).Should().Equal(expected);
    (await Page(prefix, 51, 0)).Should().Equal(expected, "the same query returns the same order");
  }

  // The app asks for 51 to show 50 and a note when there are more.
  [Theory]
  [InlineData(51, true)]
  [InlineData(100, true)]
  [InlineData(101, false)]
  public void SearchRequest_AcceptsLimitUpTo100(int limit, bool valid) =>
    new CharitySearchReqValidator().Validate(new CharitySearchReq(null, null, null, null, null, null, limit, 0))
      .IsValid.Should().Be(valid);
}
