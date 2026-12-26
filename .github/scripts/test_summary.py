"""Condenses the .trx files of `dotnet test` for GitHub Actions.

Log: the number of tests per class, indented under the project and the namespace.
Run page (GITHUB_STEP_SUMMARY): totals, failures, and every test name in a collapsed list, theory cases counted.
Failures also become annotations on the failing line.

Usage: python3 test_summary.py <folder with .trx files>
"""
import html
import os
import re
import sys
import xml.etree.ElementTree as ET
from collections import Counter, defaultdict
from pathlib import Path

NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
WORKSPACE = os.environ.get("GITHUB_WORKSPACE", os.getcwd())


def read(path):
    """Returns the project name, {namespace: {class: Counter of (method, outcome)}}, the failures and the runner's errors."""
    root = ET.parse(path).getroot()
    project, tests = path.stem, {}
    for test in root.iterfind("t:TestDefinitions/t:UnitTest", NS):
        method = test.find("t:TestMethod", NS)
        project = re.split(r"[\\/]", method.get("codeBase"))[-1].removesuffix(".dll")
        tests[test.get("id")] = (method.get("className"), method.get("name"))

    tree, failures = defaultdict(lambda: defaultdict(Counter)), []
    for result in root.iterfind("t:Results/t:UnitTestResult", NS):
        full_class, method = tests[result.get("testId")]
        method = method.removeprefix(full_class + ".").split("(")[0]
        namespace, _, name = full_class.removeprefix(project + ".").rpartition(".")
        outcome = result.get("outcome")
        tree[namespace][name][method, outcome] += 1
        if outcome == "Failed":
            failures.append((
                result.get("testName").removeprefix(project + "."),
                result.findtext("t:Output/t:ErrorInfo/t:Message", "", NS).strip(),
                result.findtext("t:Output/t:ErrorInfo/t:StackTrace", "", NS).rstrip()))
    # Such as a crashed test host, after which the results above are incomplete.
    errors = [info.findtext("t:Text", "", NS).strip() for info in root.iterfind("t:ResultSummary/t:RunInfos/t:RunInfo", NS)
              if info.get("outcome") == "Error"]
    return project, tree, failures, [e for e in errors if not e.endswith("[FAIL]")]


def describe(counts):
    """`12 passed`, or `11 passed, 1 failed`."""
    totals = Counter()
    for (_, outcome), count in counts.items():
        totals[{"Passed": "passed", "Failed": "failed"}.get(outcome, "skipped")] += count
    return ", ".join(f"{totals[k]} {k}" for k in ("passed", "failed", "skipped") if totals[k]) or "no tests"


def annotate(name, message, stack):
    place = ""
    for file, line in re.findall(r" in (.+):line (\d+)", stack):
        if file.startswith(WORKSPACE + "/"):
            place = f" file={os.path.relpath(file, WORKSPACE)},line={line}"
            break
    text = f"{name}\n{message}".replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
    print(f"::error{place}::{text}")


def main(folder):
    log, page = [], ["## Tests"]
    for path in sorted(Path(folder).glob("**/*.trx")):
        project, tree, failures, errors = read(path)
        total = describe(sum((c for classes in tree.values() for c in classes.values()), Counter()))
        log.append(f"{project}: {total}")
        page.append(f"\n### {'❌' if failures or errors else '✅'} {project}: {total}\n")
        for error in errors:
            annotate(project, error, "")
            page.append(f"<pre>{html.escape(error)}</pre>\n")
        for name, message, stack in failures:
            annotate(name, message, stack)
            page.append(f"**{html.escape(name)}**\n<pre>{html.escape(message)}\n\n{html.escape(stack)}</pre>\n")

        page.append("<details><summary>All tests</summary>\n")
        for namespace, classes in sorted(tree.items()):
            indent = "  "
            if namespace:
                log.append(f"  {namespace}")
                indent = "    "
            for name, counts in sorted(classes.items()):
                log.append(f"{indent}{name}: {describe(counts)}")
                page.append(f"- **{f'{namespace}.' if namespace else ''}{name}**: {describe(counts)}")
                for (method, outcome), count in sorted(counts.items()):
                    mark = {"Passed": "", "Failed": " (failed)"}.get(outcome, " (skipped)")
                    page.append(f"  - `{method}`{f' ×{count}' if count > 1 else ''}{mark}")
        page.append("\n</details>")

    if not log:
        log.append("No test results found.")
        page.append("\nNo test results found.")
    print("\n".join(log))
    if summary := os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(summary, "a", encoding="utf-8") as file:
            file.write("\n".join(page) + "\n")


if __name__ == "__main__":
    main(sys.argv[1])
