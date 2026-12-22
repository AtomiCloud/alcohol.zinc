namespace App.Modules.Auth.API.V1;

public record WebHandoffReq(
  string Platform,
  string? Storefront,
  string? Tier = null // preselects this plan on the web checkout
);

public record WebHandoffRes(
  string Url,
  int ExpiresInSeconds
);
