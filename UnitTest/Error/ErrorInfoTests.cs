using App.Modules.System;
using Microsoft.AspNetCore.Mvc;

namespace UnitTest.Error;

// /error-info lists every V1 problem and describes one by id. It built every
// class in App.Error.V1 with Activator, so the abstract ChallengeProblem made
// both endpoints throw (a 500 on pichu).
public class ErrorInfoTests
{
  private static readonly V1ErrorController Controller = new(null!);

  [Fact]
  public void Lists_every_problem_id()
  {
    var ids = (Controller.ErrorInfo().Result as OkObjectResult)?.Value as IEnumerable<string>;

    ids.Should().NotBeNull();
    ids.Should().Contain(["file_too_large", "invalid_file_ext"]);
  }

  [Fact]
  public void Describes_file_too_large()
  {
    var info = (Controller.Get("file_too_large").Result as OkObjectResult)?.Value;

    info.Should().NotBeNull();
    ((App.Modules.System.ErrorInfo)info!).Id.Should().Be("file_too_large");
  }
}
