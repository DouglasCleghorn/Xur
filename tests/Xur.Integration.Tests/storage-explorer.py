#!/usr/bin/env python3
"""Exercise the shared native file/scanner fixtures without host mutations."""
import os,pathlib,subprocess
repo=pathlib.Path(__file__).resolve().parents[2]
sdk=os.environ.get('XUR_DOTNET') or 'dotnet'
subprocess.run([sdk,'run','--project',str(repo/'tests/Xur.Util.Tests'),'-c','Release','--','--files'],cwd=repo,check=True)
