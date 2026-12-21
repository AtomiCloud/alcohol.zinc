namespace App.Modules.Users.API.V1;

public record SearchUserQuery(
  string? Id,
  string? Username,
  string? Email,
  bool? EmailVerified,
  bool? Active,
  int? Limit,
  int? Skip);

// REQ
public record CreateUserReq(string IdToken, string AccessToken);

public record UpdateUserReq(string IdToken, string AccessToken);

// The authorizationCode from the native Sign in with Apple sheet (valid 5 minutes, single use).
public record LinkAppleReq(string AuthorizationCode);

// RESP

public record UserPrincipalRes(string Id, string Username, string Email, bool EmailVerified, bool Active);

public record UserRes(UserPrincipalRes Principal);

// Whether Zinc holds an Apple token to revoke when the account is deleted.
public record AppleLinkRes(bool HasToken);
