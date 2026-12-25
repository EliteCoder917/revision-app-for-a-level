# Pack format

A `.revpack` is a zip with three things:

- `pack.json`: the course, topics, papers, questions, mark schemes and grade boundaries
- `assets/`: one image per diagram
- `manifest.json`: a SHA-256 hash of every file. A damaged or altered pack won't install

The types are defined in [`ContentModel.cs`](../src/Revision.Core/Content/ContentModel.cs) and written by [`packlib.py`](../tools/ingestion/revingest/packlib.py). Both check a pack before writing it. [`make_samples.py`](../tools/ingestion/make_samples.py) is a full worked example.

**Text** can include `**bold**`, `*italic*` and maths between `$` signs in linear form:

| Write | Shows |
| --- | --- |
| `$x^(2)$`, `$v_(0)$` | power, subscript |
| `$((a)/(b))$`, `$sqrt(x)$`, `$root(3,x)$` | fraction, roots |
| `$int(0,1,x^(2),x)$`, `$diff(x,y)$`, `$diffn(2,x,y)$` | integral, derivatives |
| `$sum(r=1,n,r)$`, `$lim(x→0,y)$`, `$vec(a)$`, `$abs(x)$`, `$binom(n,r)$` | sum, limit, vector, modulus, binomial |

**Answer types:** `single`, `multi`, `numeric`, `short`, `working`, `extended`, `maths`, `drawing`, `table`.

**Updating a pack:** keep question IDs the same. Changed questions get a new version, and past attempts keep the wording and marks they had. Give two copies of the same question one `canonicalId` so it's only counted once.
