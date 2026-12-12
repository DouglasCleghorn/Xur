#!/usr/bin/env python3
"""Exercise native implementations with fixture commands; leave host state untouched."""
import os,pathlib,subprocess
repo=pathlib.Path(__file__).resolve().parents[2]
sdk=os.environ.get('XUR_DOTNET') or 'dotnet'
subprocess.run([sdk,'run','--project',str(repo/'tests/Xur.Util.Tests'),'-c','Release','--','--update-all'],cwd=repo,check=True)
