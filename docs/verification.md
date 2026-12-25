# Verification report

Version 0.1.0, checked on 25 December 2026 on one Windows 11 PC with .NET SDK 10.0.405.

- **Tested:** it ran and the result was checked.
- **Blocked:** built, but it needs something this PC doesn't have.
- **Not verified:** nobody has checked it. Don't assume it works.

## Test results

| Suite | Result | Command |
| --- | --- | --- |
| App logic, storage, maths, marking | 84 of 84 passed | `dotnet test tests/Revision.Tests` |
| Real app windows | 3 of 3 passed | `dotnet test tests/Revision.UiTests` |
| Database and server functions | 10 of 10 passed | `npm test` in `supabase/tests` |
| Import tool | 11 of 11 passed | `python -m pytest -q test_ingestion.py` in `tools/ingestion` |
| Model gateway | 1 of 1 passed | `python -m pytest -q test_gateway.py` in `tools/model-gateway` |

One app test grades a real imported paper. It passes without checking anything on a PC that has no `local-packs` folder, such as GitHub's.

## The brief's acceptance cases

| Case | Status | Evidence |
| --- | --- | --- |
| 1. Two boards, restart, separate profiles | Tested | `Profiles_and_boards_stay_separate_after_restart` |
| 2. Import a mixed paper as native controls | Tested | `test_ingestion.py` checks structure, marks and types against a fixture. The UI journey answers the controls |
| 3. Live maths editing, save and reload | Tested | `MathsTests` and `Calculus_typing_editing_and_reload_in_the_real_control` |
| 4. 11 of 15 is 73.3%, late and repeated replies | Tested | `Marks_arriving_out_of_order_total_11_of_15_with_no_extra_ai_calls` |
| 5. Offline, restart, reconnect, hidden mock feedback | Tested | `Offline_restart_and_reconnect_lose_nothing_and_never_score_zero` and the mock test |
| 6. Coverage 6/10, then 6/11 after a new pack | Tested | `Coverage_first_and_latest_attainment_and_duplicates` |
| 7. Grade edges, missing tables, weighting | Tested | `Grade_edges_missing_tables_and_weighting` |
| 8. Bad AI replies, rate limits, prompt injection, cross-account access | Tested with stand-ins | **No real AI model has marked an answer** |
| 9. Install, use offline, update, keep work | Tested | 0.1.0 was installed, used and updated to 0.1.1 from a local folder. The session, answer, result and bookmark survived |
| 10. Sign up, verify, second PC, reset password | Tested with a stand-in | Two app data folders and a fake server. **Not tested on a real Supabase project, with real emails or on a second PC** |
| 11. Six people over three days, £2 minus 3p | Tested | Run against the real SQL in PGlite, a local copy of Postgres |

## Blocked

| Feature | What it needs |
| --- | --- |
| Accounts, sync and shared packs | A Supabase project. The SQL has only run in PGlite |
| Verification and reset emails | A Supabase project and an SMTP sender |
| AI marking and question generation | A model on your PC, or a server with one |
| Shared AI for the group | The items above, plus a tunnel and a deployed function |
| Updates from GitHub | A published release. The update test used a local folder |
| An installer without a Windows warning | A code-signing certificate |

## Off on purpose

- **Gemini:** both the server and the database refuse it. Its integration was tested with a stand-in reply only. The API key was checked once by listing models; no prompt was sent.
- **Payments:** a sandbox only.

## Not verified

- The GitHub Actions workflow. It has never run.
- Two people spending the last AI request at the same instant. The SQL locks the row, but PGlite has one connection, so the test ran them one after the other.
- Screen readers. Controls have names and work through Windows UI Automation, but nobody has used the app with Narrator.
- Windows 10 and Arm PCs.

## Imported papers

These stay on this PC and aren't in the repository.

| Course | Ready | Waiting for review |
| --- | ---: | ---: |
| Edexcel Physics | 319 | 80 |
| Edexcel Maths | 185 | 163 |
| Edexcel Chemistry | 170 | 71 |
| Edexcel Biology A | 178 | 61 |
| Edexcel Biology B | 176 | 57 |
| AQA Physics | 455 | 118 |
| AQA Chemistry | 366 | 177 |
| AQA Biology | 224 | 43 |
| AQA Psychology | 722 | 152 |
| **Total** | **2,795** | **922** |

- **2,795 questions are ready** and 922 wait in the review queue. Only 4 papers are complete with a matching boundary, so only those can show a real grade.
- **About 7,400 question papers aren't imported.** OCR, WJEC, Eduqas, CAIE and Edexcel IAL need their own page readers, as do the subjects not listed.
- **AQA Maths isn't supported.** Its fonts don't decode.
- **44 papers are scans** and need text recognition, which hasn't been built.
- **Grade boundaries:** 2,063 sets from June 2023 to June 2026.

### How accurate is the import?

The last check compared 24 random questions from six courses with their original pages, by eye:

- **21 matched.**
- **3 had an instruction under the wrong part.** Nothing was missing. That rule has since been corrected, but a new sample wasn't taken.

Earlier samples found worse faults, such as lost powers and minus signs read as digits. Each was fixed at its cause, with a test where possible. The sample is small, so expect some faults to remain, most likely in maths. It checked the questions, not the mark schemes.

No teacher has checked the questions, topics or mark schemes. Passing the automatic checks doesn't prove a question is right, so the app labels every one as imported automatically until a person approves it.
