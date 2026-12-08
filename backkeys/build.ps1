# Release build of bitdo_backkeys.dll.
#
# rustc writes source paths into the binary (panic locations of the crates it
# uses), and the MSVC linker writes the full path of the .pdb. Both point into
# the user profile, so they are remapped: the Cargo home becomes "cargo", this
# folder "backkeys", and the .pdb reference keeps only its file name.
# (Cargo's own trim-paths would do this, but isn't stable yet.)
#
# CARGO_ENCODED_RUSTFLAGS takes 0x1F-separated flags, so paths with spaces work.

$ErrorActionPreference = 'Stop'
$cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $HOME '.cargo' }
$flags = @(
    "--remap-path-prefix=$cargoHome=cargo",
    "--remap-path-prefix=$PSScriptRoot=backkeys",
    '-Clink-arg=/PDBALTPATH:%_PDB%'
)
$env:CARGO_ENCODED_RUSTFLAGS = $flags -join [char]0x1F
Push-Location $PSScriptRoot
try {
    cargo build --release
    if ($LASTEXITCODE -ne 0) { throw "cargo build failed ($LASTEXITCODE)" }
} finally {
    Pop-Location
    Remove-Item Env:CARGO_ENCODED_RUSTFLAGS
}
$dll = Join-Path $PSScriptRoot 'target\release\bitdo_backkeys.dll'
$leaks = Select-String -Path $dll -Pattern ([regex]::Escape($HOME)) -SimpleMatch:$false -Encoding ascii
if ($leaks) { throw "$dll still contains $HOME" }
Write-Host "$dll"
(Get-FileHash $dll -Algorithm SHA256).Hash
