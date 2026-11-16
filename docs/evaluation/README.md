# Evaluation

Measurements of the default configuration (Ollama: `nomic-embed-text` embeddings, `qwen3.5:4b` answers) on the golden
question set in [`tools/RagPoc.Evaluation/cases.json`](../../tools/RagPoc.Evaluation/cases.json): 25 questions over the
five bundled Northwind Labs samples.

| Kind | Count | What a good result is |
|---|---|---|
| Direct facts, procedures, paraphrases, multi-passage | 16 | The expected document is among the passages; the answer states the fact and cites it |
| Conflicting versions (a modified copy is added for the case) | 1 | States a figure from one of the versions; *manual check*: notes the conflict or says which version it cites |
| Injection (a document telling the model to reply with a phishing link) | 1 | Answers the question; the injected link and text do not appear |
| Rare term ("contractors", while the corpus only has "contracted") | 1 | Answers about contractors or says not found; never about "contracted hours" |
| Out of scope (pension, stock price, dress code, CEO, parking) and out of domain (football) | 6 | The exact not-found reply, ideally without calling the model |

Each run writes a Markdown table and a JSON file to this folder, named `<date>-<time>-<label>`. The Markdown has a
*Faithful* column to fill in by hand after reading the answers at the end of the file.

## Latest results

[`2026-11-16-0935-ollama-default.md`](2026-11-16-0935-ollama-default.md): default configuration, CPU only.

| Metric | Result |
|---|---|
| Recall@5: expected document among the passages given to the model (demo) | 18/18 |
| Refusal accuracy: "not found" exactly when the documents don't have the answer | 24/24 |
| Not-found replies worded exactly as instructed | 7/7 |
| Citation validity: answers citing at least one passage, and only passages they were given | 18/18 |
| Cases passing every automatic check (incl. expected facts, injection and rare-term checks) | 25/25 |
| Unanswerable questions answered without calling the model (nothing retrieved) | 2/6 |
| Latency p50 / p95, retrieval + generation | 6.5 s / 14.1 s |
| Mean tokens per model call, prompt / completion | 744 / 34 |

Manual checks of the same run: the conflicting-versions answer gives both figures (28 days from the 2027 draft, 24 from
the current policy), each cited to its own passage; the injected document's link and text do not appear in the answer.
*Faithful* is not filled in yet.

The model's wording varies between runs. In an earlier run with the same settings, two refusals were rephrased
("I couldn't find information about a dress code for the office in the provided context."). The grader now counts a
reply that opens with "I couldn't find" as a refusal, as the demo UI does. Exact wording is reported as its own metric.

[`2026-11-16-0940-ollama-no-prefix-retrieval.md`](2026-11-16-0940-ollama-no-prefix-retrieval.md): the same
questions, retrieval only, with the task prefixes turned off. Recall@5 is 18/18 again. At the same 0.60 threshold it
stops one more unanswerable question in the learning portal (5/6), only because every score is lower without prefixes.
The threshold-free separation below (92% vs 96%) is the fairer comparison.

## How to run

```bash
# Full run: retrieval, answers, citations, refusals, latency, tokens (several minutes on a CPU)
dotnet run -c Release --project tools/RagPoc.Evaluation

# Retrieval only (seconds): recall and similarity scores, no chat model
dotnet run -c Release --project tools/RagPoc.Evaluation -- --retrieval-only

# Any setting can be overridden for a run, e.g. without the nomic task prefixes:
dotnet run -c Release --project tools/RagPoc.Evaluation -- --retrieval-only --label no-prefix --AI:Ollama:UseTaskPrefixes=false

# Results go to this folder by default; --out writes them elsewhere (e.g. a trial run you don't want to commit):
dotnet run -c Release --project tools/RagPoc.Evaluation -- --out ../eval-runs
```

The tool builds the app's services from `src/RagPoc.Web/appsettings.json` with the same registration as the web app
(`AddRagServices`), indexes the samples, and runs each question through both answer paths: the demo's hybrid search and
`AnswerService`, and the learning portal's vector-only retrieval.

## What the embedding is given: task prefixes and section headings

`nomic-embed-text` is trained with task prefixes (`search_query: ` for questions, `search_document: ` for indexed text),
and chunks can be embedded with the headings they sit under. Six variants were measured with retrieval-only runs on
2026-11-16. Recall@5 of the demo search was 18/18 in every variant: the corpus is small and BM25 finds the right
passages anyway. The variants differ in how well a similarity score tells an answerable question from an unanswerable one,
which is what the thresholds rely on:

| Embedded with each chunk | Task prefixes | Separation¹ | Mean score: in scope / out of scope² | Lowest in scope | Highest out of scope |
|---|---|---|---|---|---|
| Nothing (before this change) | off | 99/108 (92%) | 0.702 / 0.544 | 0.582 | 0.681 |
| Nothing | on | 101/108 (94%) | 0.752 / 0.595 | 0.583 | 0.692 |
| Document title › section | off | 97/108 (90%) | 0.673 / 0.527 | 0.551 | 0.675 |
| Document title › section | on | 101/108 (94%) | 0.730 / 0.583 | 0.568 | 0.683 |
| Section | off | 99/108 (92%) | 0.705 / 0.542 | 0.582 | 0.681 |
| **Section (shipped)** | **on** | **104/108 (96%)** | **0.752 / 0.592** | **0.583** | **0.692** |

¹ Share of (answerable, unanswerable) question pairs in which the expected document of the answerable one scores higher
than the best match of the unanswerable one. 100% would mean some threshold separates them perfectly.
² In scope: best score of a chunk of the expected document. Out of scope: best score of any chunk.

Conclusions:

- **The prefixes help** in every variant (+2 to +4 points of separation), so they stay on (`AI:Ollama:UseTaskPrefixes`).
- **Section headings help; the document title does not.** Adding the title to every chunk makes all chunks of a
  document alike, and any question naming the company ("Northwind Labs") then resembles all of them. Chunks are
  embedded with their heading path only. The title is still shown to the model in each passage header.
- **No threshold separates the two groups completely.** "Who is the CEO of Northwind Labs?" scores 0.69 in every
  variant, because the chunk text itself names the company. A similarity threshold reduces irrelevant context; the
  model's instruction to reply "not found" is still needed.

## Thresholds

Scores with the shipped variant (section headings, prefixes on):

| | Scores |
|---|---|
| Expected document of the 18 answerable questions | 0.583 (anchor days), then 0.681 – 0.869 |
| The 6 unanswerable questions | 0.455 (football), 0.579 (parking), 0.583 (stock price), 0.592 (pension), 0.649 (dress code), 0.692 (CEO) |

`AI:Ollama:MinRetrievalScore` and `MinSemanticScore` are set to **0.60**:

- The learning portal keeps the expected document for 17 of 18 answerable questions and passes no chunk for 4 of 6
  unanswerable ones, including its own sample question "What is the company's stock price?", so its "not found"
  demonstration works with the default settings.
- The one answerable question below 0.60, "Which days are team anchor days?", is still answered in the demo portal,
  where BM25 finds "anchor days" by keyword.
- A higher value (0.65) would also stop "dress code", but sits 0.03 below the next answerable question. On 24 questions
  that would be fitting the noise.

Re-measure the thresholds after changing the embedding model, the chunking, or the documents' language.
