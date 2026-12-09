from pathlib import Path

from unity_devkit.build_unity import gradle_cache_tag


def write_project_version(project_path: Path, version: str | None) -> None:
    settings = project_path / "ProjectSettings"
    settings.mkdir(parents=True)
    if version is not None:
        (settings / "ProjectVersion.txt").write_text(f"m_EditorVersion: {version}\n")


def test_tag_pins_the_editor_version(tmp_path: Path) -> None:
    write_project_version(tmp_path, "6000.0.66f1")

    assert gradle_cache_tag(tmp_path) == "gradle-home-v1-6000.0.66f1"


def test_tag_marks_an_unreadable_editor_version(tmp_path: Path) -> None:
    write_project_version(tmp_path, None)

    assert gradle_cache_tag(tmp_path) == "gradle-home-v1-unknown"
