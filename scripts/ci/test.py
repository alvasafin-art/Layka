"""Run one CI partition in fresh test hosts to release Skia and ONNX allocations."""
import argparse
import subprocess


def partitions():
    # Balance by host time, not number of cases. Keep the original Linux host
    # boundaries on both platforms. Each remaining filter is the complement of
    # everything assigned so far, including for new classes and namespaces.
    groups = {"app-a": [], "app-b": [], "app-c": [], "core-models": [], "core-render": []}
    excluded = []
    for shard, letters in (("app-a", "ABC"), ("app-b", "DEF"), ("app-b", "GHI"),
                           ("app-c", "JKLM"), ("app-a", "NOPQ"), ("app-c", "RS")):
        prefixes = ["Layka.App.Tests." + letter for letter in letters]
        groups[shard].append("|".join("FullyQualifiedName~" + p for p in prefixes))
        excluded.extend("FullyQualifiedName!~" + p for p in prefixes)
    groups["app-c"].append("&".join(excluded))

    excluded = []
    # Keep model arenas away from high-depth and general rendering tests.
    for suite in ("LocalSelectionGeometryTests", "PreciseObjectSelectionTests",
                  "BackgroundMattingTests", "TrimapMattingTests", "SubjectModelTests",
                  "PromptSegmentationTests", "SceneDepthTests", "ViewportOcclusionTests",
                  "PyramidPatchTests", "LayerEffectsPerformanceTests", "SessionFuzzTests"):
        shard = "core-models" if suite != "SessionFuzzTests" else "core-render"
        pattern = "Layka.Core.Tests." + suite + "."
        groups[shard].append("FullyQualifiedName~" + pattern)
        excluded.append("FullyQualifiedName!~" + pattern)
    for family in ("HighPrecision", "Scene", "Viewport"):
        pattern = "Layka.Core.Tests." + family
        groups["core-render"].append("&".join(excluded + ["FullyQualifiedName~" + pattern]))
        excluded.append("FullyQualifiedName!~" + pattern)
    groups["core-render"].append("&".join(excluded))
    return groups


def main():
    groups = partitions()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("shard", choices=groups)
    shard = parser.parse_args().shard
    project = "App" if shard.startswith("app-") else "Core"
    failed = False
    for expression in groups[shard]:
        command = ["dotnet", "test", f"tests/Layka.{project}.Tests", "-c", "Release",
                   "--no-build", "-m:1", "--filter", expression, "--logger", "console;verbosity=normal",
                   "--", "RunConfiguration.TreatNoTestsAsError=true"]
        # Collect all failures, including a crashed or unexpectedly empty host.
        if subprocess.run(command).returncode:
            failed = True
    raise SystemExit(int(failed))


if __name__ == "__main__":
    main()
