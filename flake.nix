{
  description = "OrbitRender development environment";

  inputs.nixpkgs.url = "github:NixOS/nixpkgs/nixos-24.11";

  outputs = { self, nixpkgs }:
    let
      systems = [ "x86_64-linux" "aarch64-linux" ];
      forAllSystems = nixpkgs.lib.genAttrs systems;
      orbitBuildUi = pkgs:
        pkgs.writeShellScriptBin "orbit-build-ui" ''
          set -euo pipefail
          exec ${pkgs.bash}/bin/bash "$PWD/UiToolkitRuntime/build-assets.sh" "$@"
        '';
    in {
      packages = forAllSystems (system:
        let pkgs = import nixpkgs { inherit system; };
        in {
          orbit-build-ui = orbitBuildUi pkgs;
          default = orbitBuildUi pkgs;
        });

      apps = forAllSystems (system: {
        orbit-build-ui = {
          type = "app";
          program = "${self.packages.${system}.orbit-build-ui}/bin/orbit-build-ui";
        };
        default = {
          type = "app";
          program = "${self.packages.${system}.orbit-build-ui}/bin/orbit-build-ui";
        };
      });

      devShells = forAllSystems (system:
        let pkgs = import nixpkgs { inherit system; };
        in {
          default = pkgs.mkShell {
            packages = with pkgs; [
              dotnet-sdk_8
              mono
              ffmpeg
              (orbitBuildUi pkgs)
            ];

            shellHook = ''
              echo "UI Toolkit bundles: run 'orbit-build-ui' or 'bash ./build.sh'. Set UNITY_EDITOR to your Unity Editor executable, or extract the CI ui-bundles artifact into OrbitRender/bin/Release/ui/."
            '';

            DOTNET_CLI_TELEMETRY_OPTOUT = "1";
          };
        });
    };
}
