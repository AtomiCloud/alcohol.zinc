using App.Error;

namespace UnitTest.Error;

// The app picks its error words by a problem's Id (the last part of its RFC 7807
// type), and /error-info/{id} returns the first class with that Id. Two classes
// sharing an Id made "file too large" read as "wrong file type".
public class ProblemIdTests
{
  [Fact]
  public void Every_V1_problem_has_its_own_id()
  {
    var ids = typeof(IDomainProblem).Assembly.GetTypes()
      .Where(t => t.IsClass && !t.IsAbstract && t.Namespace == "App.Error.V1" && typeof(IDomainProblem).IsAssignableFrom(t))
      .Select(t => (string)t.GetProperty("Id")!.GetValue(Activator.CreateInstance(t))!)
      .ToList();

    ids.Should().NotBeEmpty();
    ids.Should().OnlyHaveUniqueItems();
  }
}
