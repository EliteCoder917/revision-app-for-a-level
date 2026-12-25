# Importing papers

This tool runs on your PC and is separate from the student app. It rebuilds questions as native content: real text, typeset maths, tables, answer boxes and separate diagrams.

```powershell
cd tools/ingestion
python -m venv .venv
.venv/Scripts/pip install pymupdf
.venv/Scripts/python -m revingest.admin
```

1. Put PDFs in `A Level Past Papers/<Subject>/<Board>/<Paper>/Question Papers` and `Mark Schemes`.
2. Choose a course and press **Import papers**.
3. Work through **Needs review**. The original page is on the left and the rebuilt question on the right. Fix the wording, crop a diagram or edit the marking points, then **Approve**.
4. Press **Export packs**, then build your own installer with `./build/pack.ps1 -Version <version> -Private`. The questions, grade boundaries and a link to the original PDFs come with it. You can also open **Resources > Add a folder** and choose `local-packs`.

## How questions are checked

A question is rebuilt as text only if its marks add up, every part has a mark scheme, the symbols decode properly, all options are present and almost no wording is missing.

Anything else is **shown as printed**: a picture of just that question, without its answer lines, with the usual answer boxes. If its mark scheme couldn't be read either, that's shown as printed too. This keeps papers complete without showing wrong wording. Approving a rebuilt version in the review tool replaces the picture.

A paper is complete when every question was found and the marks reach the full total. Otherwise it's marked "(part)" and isn't graded.

Passing the checks isn't proof that a question is right. The app labels it as imported automatically until a person approves it.

## Symbols

Exam PDFs often store symbols under the wrong code. A minus sign can be saved as "3". The importer looks at how each symbol is drawn and compares it with a standard symbol font, so `−`, `=`, `×`, Greek letters and tall brackets come out correctly. If it can't recognise one, the question goes to review.

## What it can't do yet

- **Scanned papers:** Edexcel scans are read with the text recogniser built into Windows. Scans from other boards are listed in `local-packs/inventory.csv`.
- **Layouts:** Edexcel A level, AQA and OCR Computer Science are supported. Other OCR subjects, WJEC, Eduqas, CAIE and Edexcel IAL need their own parsers.
- **AQA Maths:** its fonts don't decode, so nothing is imported.
- **Hard equations**, such as integrals and column vectors, are sent to review.
- **Shared background:** when several numbered questions share one passage, it's only attached to the first.

## Copyright

Physics & Maths Tutor allows downloads for personal, non-commercial use only. Exam boards own their papers. Packs made from them are marked local-only: don't upload or share them.
