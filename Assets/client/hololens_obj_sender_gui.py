#!/usr/bin/env python3
"""
Compatibility launcher for the unified client UI.

This file is kept to avoid breaking old shortcuts/commands.
It forwards execution to `model_sender.py`.
"""

from model_sender import main


if __name__ == "__main__":
    main()
