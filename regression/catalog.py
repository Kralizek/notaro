"""The names of the acceptance scenarios, and how results and the required cases refer to them. Used by the harness and by the workflows."""
import json, pathlib

FOLDER = pathlib.Path(__file__).resolve().parent
DOMAINS = json.loads((FOLDER / "scenarios.json").read_text(encoding="utf-8"))
TITLES = {name: title for domain in DOMAINS.values() for name, title in domain["scenarios"].items()}
DOMAIN = {name: key for key, domain in DOMAINS.items() for name in domain["scenarios"]}
KIND = {name: DOMAINS[key].get("kind", "functional") for name, key in DOMAIN.items()}
# Until 1.0.0-alpha.2, scenarios had numbers. Only reports about older revisions need them.
FORMER = json.loads((FOLDER / "former-identifiers.json").read_text(encoding="utf-8"))
# The format of result.json. Files without a number are from the time of the former identifiers.
RESULT_FORMAT = 2
TARGETS = {"linux x64": "Linux x64", "linux arm64": "Linux arm64", "windows x64": "Windows x64", "macos arm64": "macOS arm64"}


# Cases that stand for named tests of this repository. They test its source, and no files of a release.
REPOSITORY_TESTS = "demonstrated_by_named_tests"


class UnknownNames(ValueError):
    pass


def is_repository_test(case):
    return case.startswith(REPOSITORY_TESTS)


def of_kind(kind):
    return [name for name in TITLES if KIND[name] == kind]


def read_coverage(text, former=False):
    """The marks of each required case by its name. The list of an older revision is translated only on request."""
    cases = {}
    for line in text.splitlines():
        scenario, *rest = line.split()
        if former and scenario in FORMER:
            scenario = FORMER[scenario]
        if scenario not in TITLES:
            raise UnknownNames(f"unknown scenario '{scenario}' in the required cases")
        cases[" ".join([scenario, *rest[:3]])] = rest[3:]
    return cases


def applicable(cases, system):
    """Names of the cases that an operating system can show."""
    return [name for name, marks in cases.items() if f"not-on:{system}" not in marks]


def read_result(text, former=False):
    """A result document. One with the former identifiers is never mistaken for a current one: it is refused, or translated on request."""
    document = json.loads(text)
    version = document.get("format")
    if version is None and former:
        for r in document["results"]:
            if r["scenario"] not in FORMER:
                raise UnknownNames(f"unknown scenario '{r['scenario']}' in a result without a format")
            r["scenario"] = FORMER[r["scenario"]]
    elif version != RESULT_FORMAT:
        raise UnknownNames(f"the result has the format {version or 'of the former identifiers'}, not {RESULT_FORMAT}")
    unknown = {r["scenario"] for r in document["results"]} - TITLES.keys()
    if unknown:
        raise UnknownNames(f"unknown scenarios in a result: {', '.join(sorted(unknown))}")
    return document


def case_name(r):
    """Like a line of coverage.txt without its marks."""
    return " ".join([r["scenario"], r["case"], r["sdk"] or "-", r["platform"] or "-"])


def explain(name):
    """A case for people who do not know the list: what it is about, and where it ran."""
    scenario, case, sdk, platform = name.split()[:4]
    where = [f".NET SDK {sdk}" if not sdk.startswith("net") else sdk] * (sdk != "-") + [{"vstest": "VSTest", "mtp": "MTP"}.get(platform, platform)] * (platform != "-")
    return f"{scenario} / {case}" + (f" ({', '.join(where)})" if where else "") + f": {TITLES[scenario]}"
