"""Joins the migrations into supabase/setup.sql, the single file to paste into the SQL editor."""
from pathlib import Path
here = Path(__file__).parent
head = "-- Revise: complete database setup. Paste all of this into the Supabase SQL editor and press Run.\n-- Built from supabase/migrations by build_setup.py. Safe to run again: it keeps existing data.\n\nbegin;\n\n"
body = "\n".join(f"-- ===== {p.name} =====\n{p.read_text('utf-8')}" for p in sorted((here / "migrations").glob("*.sql")))
(here / "setup.sql").write_text(head + body + "\ncommit;\n\nselect 'Setup finished. The first account you create in the app becomes the owner.' as result;\n", "utf-8", newline="\n")
print("setup.sql", len(head + body))
