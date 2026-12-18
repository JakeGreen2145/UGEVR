"""Compare live and later SteamVR timing records for one stationary game session."""
import argparse
import json
from pathlib import Path

if __package__:
    from .verify_simulated_gameplay import stationary_timing
    from .verify_simulated_launches import payload_hashes, require, verify_session
else:
    from verify_simulated_gameplay import stationary_timing
    from verify_simulated_launches import payload_hashes, require, verify_session


def audit(archive, folder):
    session = verify_session(folder, payload_hashes(archive))
    windows = stationary_timing(folder, session["pid"])
    require(windows and all("history" in w for w in windows.values()), "Missing timing history")
    return dict(run=session["run"], windows=windows, physical_gameplay_validated=False,
                passed=all(w["passed"] for w in windows.values()))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("archive", type=Path)
    parser.add_argument("session", type=Path)
    args = parser.parse_args()
    result = audit(args.archive, args.session)
    print(json.dumps(result, indent=2))
    raise SystemExit(0 if result["passed"] else 1)
