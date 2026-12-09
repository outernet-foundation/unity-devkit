from __future__ import annotations

import shutil
from pathlib import Path
from typing import Annotated

import typer
from bashrun.bash import bash, bash_output

from build_artifact_registry.builds import build_repository, push_build
from build_artifact_registry.cache import restore, save
from build_artifact_registry.setup_oras import install_oras
from .identity import builds_registry, cache_key, cache_registry
from .license_restore import restore_or_activate_license
from .player_build import PLATFORM_BUILD_TARGETS, build_player, editor_version, resolve_unity_project
from .upm_cache import restore_upm_cache, save_upm_cache

app = typer.Typer(add_completion=False, pretty_exceptions_show_locals=False)

GRADLE_CACHE_NAME = "gradle-home"
GRADLE_CACHE_SCHEMA = "gradle-home-v1"


@app.command()
def build_unity(
    project: Annotated[str, typer.Option(help="Project name (the 'name' field of its unity-devkit.json)")],
    platform: Annotated[str, typer.Option(help="Target platform (a key of the project's 'platforms' map)")],
    version: Annotated[
        str,
        typer.Option(
            help="Bare version base; with --commit-count renders bundleVersion={version}+{commit-count}; empty builds unversioned"
        ),
    ] = "",
    pr_number: Annotated[
        str, typer.Option(help="Pull-request number; empty on non-PR runs selects the dev cache scope")
    ] = "",
    commit_count: Annotated[
        int,
        typer.Option(help="Commit count rendering AndroidBundleVersionCode and the +{count} bundleVersion suffix"),
    ] = 0,
    license_cache_key: Annotated[
        str,
        typer.Option("--license-cache-key", help="ORAS tag the license cache restores under; empty uses today's tag"),
    ] = "",
    registry: Annotated[
        str,
        typer.Option(
            help="Build-artifact registry root; supplied runs the CI shape (license/UPM/library caches, "
            "build-output push), empty is the local build"
        ),
    ] = "",
    development: Annotated[bool, typer.Option("--development", help="Development build column")] = False,
) -> None:
    # Resolve the project and derive the run's cache identities
    parsed_pr_number = int(pr_number) if pr_number else None
    derived_cache_key = cache_key(project, platform, parsed_pr_number)
    library_cache_registry = cache_registry(registry)
    builds_namespace = builds_registry(registry)
    project_path = resolve_unity_project(project).path
    gradle_home = Path.home() / ".gradle"
    android_build = PLATFORM_BUILD_TARGETS.get(platform) == "Android"

    # If a registry is given
    if registry:
        # Restore the license, UPM, and library caches
        install_oras()
        restore_or_activate_license(library_cache_registry, license_cache_key or None)
        restore_upm_cache(project_path, library_cache_registry)
        restore(
            library_cache_registry,
            "unity-library",
            derived_cache_key,
            Path("."),
            fallback_tags=[cache_key(project, platform, None)] if parsed_pr_number is not None else None,
        )

    # If a registry is given and the platform targets Android
    if registry and android_build:
        # Restore the Gradle module cache
        gradle_home.mkdir(parents=True, exist_ok=True)
        restore(library_cache_registry, GRADLE_CACHE_NAME, gradle_cache_tag(project_path), gradle_home)

    # Build the player and print the artifacts it produced
    artifacts = build_player(
        project,
        platform,
        version=version,
        commit_count=commit_count,
        development=development,
    )
    for artifact in artifacts:
        print(f"Built: {artifact}")

    # If no registry is given
    if not registry:
        # Return without pushing
        return

    # Prune the package directory redundant with the UPM cache
    package_cache = project_path / "Library" / "PackageCache"
    if package_cache.exists():
        shutil.rmtree(package_cache)

    # Save the library and UPM caches
    relative_project_path = project_path.relative_to(Path.cwd())
    save(library_cache_registry, "unity-library", derived_cache_key, Path("."), [f"{relative_project_path}/Library/"])
    save_upm_cache(project_path, library_cache_registry)

    # If the platform targets Android and the Gradle module cache is present
    if android_build and (gradle_home / "caches" / "modules-2").is_dir():
        # Save the Gradle module cache
        save(
            library_cache_registry, GRADLE_CACHE_NAME, gradle_cache_tag(project_path), gradle_home, ["caches/modules-2"]
        )

    # Stage the built outputs and reports for the builds shelf
    build_directory = project_path / "Build"
    if build_directory.is_dir():
        artifact_directory = Path("/tmp/unity-builds")
        shutil.rmtree(artifact_directory, ignore_errors=True)
        artifact_directory.mkdir(parents=True)
        report_directory = Path("/tmp/unity-build-reports")
        shutil.rmtree(report_directory, ignore_errors=True)
        if platform == "Linux":
            shutil.copytree(build_directory, artifact_directory, dirs_exist_ok=True)
        else:
            binaries = [file for file in build_directory.rglob("*") if file.suffix in {".apk", ".exe"}]
            if len(binaries) != 1:
                raise SystemExit(
                    f"build for ({project}, {platform}) must produce exactly one binary, "
                    f"found {len(binaries)} ({', '.join(file.name for file in binaries)})"
                )
            shutil.copy2(binaries[0], artifact_directory / binaries[0].name)
            for report in build_directory.rglob("BuildReport.json"):
                destination = report_directory / report.relative_to(build_directory)
                destination.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy2(report, destination)
    artifact_directory = Path("/tmp/unity-builds")

    # If the build produced nothing to push
    if not artifact_directory.is_dir() or not any(artifact_directory.iterdir()):
        # Stop
        print("No build artifacts to push")
        return

    # Push the outputs and reports to the builds shelf under the cache key and the head commit
    head_sha = bash_output("git rev-parse HEAD").strip()
    tags = (derived_cache_key, f"sha-{head_sha}")
    if platform == "Linux":
        staging = Path("/tmp/unity-builds-push")
        staging.mkdir(parents=True, exist_ok=True)
        tar_path = staging / "build.tar"
        bash(f"tar -cf {tar_path} -C {artifact_directory} .")
        try:
            for build_tag in tags:
                push_build(builds_namespace, project, platform, build_tag, staging, ["build.tar"])
        finally:
            tar_path.unlink(missing_ok=True)
    else:
        paths = sorted(
            str(path.relative_to(artifact_directory)) for path in artifact_directory.rglob("*") if path.is_file()
        )
        for build_tag in tags:
            push_build(builds_namespace, project, platform, build_tag, artifact_directory, paths)
        report_directory = Path("/tmp/unity-build-reports")
        if report_directory.is_dir():
            report_paths = sorted(
                str(path.relative_to(report_directory)) for path in report_directory.rglob("BuildReport.json")
            )
            for build_tag in tags:
                push_build(builds_namespace, project, f"{platform}-report", build_tag, report_directory, report_paths)
    repository = build_repository(builds_namespace, project, platform)
    print(f"Pushed build artifacts: {repository} ({', '.join(tags)})")


def gradle_cache_tag(project_path: Path) -> str:
    return f"{GRADLE_CACHE_SCHEMA}-{editor_version(project_path) or 'unknown'}"
