{
  inputs = {
    # util
    flake-utils.url = "github:numtide/flake-utils";
    treefmt-nix.url = "github:numtide/treefmt-nix";
    pre-commit-hooks.url = "github:cachix/pre-commit-hooks.nix";

    # registry
    nixpkgs.url = "nixpkgs/nixos-unstable";
    nixpkgs-2505.url = "nixpkgs/nixos-25.05";
    atomipkgs.url = "github:AtomiCloud/nix-registry/v6";

    # dotnetlint input, with its own nixpkgs follows. The other tools come from atomipkgs above (registry v6 too).
    atomipkgs-lint.url = "github:AtomiCloud/nix-registry/v6";
    atomipkgs-lint.inputs.nixpkgs-2605.follows = "nixpkgs-2505";
    atomipkgs-lint.inputs.nixpkgs-unstable.follows = "nixpkgs";
    atomipkgs-lint.inputs.flake-utils.follows = "flake-utils";
    atomipkgs-lint.inputs.treefmt-nix.follows = "treefmt-nix";
    atomipkgs-lint.inputs.pre-commit-hooks.follows = "pre-commit-hooks";

  };
  outputs =
    { self

      # utils
    , flake-utils
    , treefmt-nix
    , pre-commit-hooks

      # registries
    , atomipkgs
    , atomipkgs-lint
    , nixpkgs
    , nixpkgs-2505

    } @inputs:
    (flake-utils.lib.eachDefaultSystem
      (
        system:
        let
          pkgs = nixpkgs.legacyPackages.${system};
          pkgs-2505 = nixpkgs-2505.legacyPackages.${system};
          atomi = atomipkgs.packages.${system};
          atomi-lint = atomipkgs-lint.packages.${system};
          pre-commit-lib = pre-commit-hooks.lib.${system};
        in
        with rec {
          pre-commit = import ./nix/pre-commit.nix {
            inherit packages pre-commit-lib formatter;
          };
          formatter = import ./nix/fmt.nix {
            inherit treefmt-nix pkgs;
          };
          packages = import ./nix/packages.nix
            {
              inherit pkgs atomi atomi-lint pkgs-2505;
            };
          env = import ./nix/env.nix {
            inherit pkgs packages;
          };
          devShells = import ./nix/shells.nix {
            inherit pkgs env packages;
            shellHook = checks.pre-commit-check.shellHook;
          };
          checks = {
            pre-commit-check = pre-commit;
            format = formatter;
          };
        };
        {
          inherit checks formatter packages devShells;
        }
      )
    )
  ;

}
