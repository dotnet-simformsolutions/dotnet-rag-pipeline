# Evaluation run: ollama-no-prefix-retrieval

Run 2026-11-16 09:40 UTC over the bundled Northwind Labs samples with `tools/RagPoc.Evaluation/cases.json`.

| Setting | Value |
|---|---|
| Embeddings | Ollama · `nomic-embed-text` |
| Task prefixes (query / document) | `(none)` / `(none)` |
| Chat model | not called (retrieval only) |
| Learning portal: Top-K / min score | 4 / 0.60 |
| Demo search: min semantic score | 0.60 |
| Prompt budget | 5,376 tokens |

## Summary

| Metric | Result |
|---|---|
| Demo recall@5 (expected source among the passages) | 18/18 (100%) |
| Demo: out-of-scope questions with no model call | 2/6 (33%) |
| Learning: expected source passes Top-4 and min score 0.60 | 17/18 (94%) |
| Learning: out-of-scope questions with zero relevant chunks | 5/6 (83%) |
| Separation: in-scope source scores above out-of-scope top scores | 99/108 (92%) |
| Mean score: in-scope expected source / out-of-scope top | 0.705 / 0.542 |
| Lowest best score of an expected source (in scope) | 0.582 |
| Highest top score of an out-of-scope question | 0.681 |
| Suggested min score (midpoint, if they separate) | they overlap: no threshold separates them |
| Cases passing the retrieval checks | 25/25 (100%) |

## Cases

Scores are cosine similarities from the learning portal's vector search. *Faithful* is for a person to fill in after reading the answers below.

| Case | Type | Expected | Recall@5 | Model called | Top score | Expected source score | Learning chunks | Answer check | Citations | Time | Faithful |
|---|---|---|---|---|---|---|---|---|---|---|---|
| annual-leave | direct-fact | answer | yes | yes | 0.759 | 0.759 | 4 | pass | – | 0.1 s | |
| hotel-limit | direct-fact | answer | yes | yes | 0.621 | 0.621 | 1 | pass | – | 0.0 s | |
| business-plan-price | direct-fact | answer | yes | yes | 0.665 | 0.665 | 3 | pass | – | 0.0 s | |
| password-length | direct-fact | answer | yes | yes | 0.625 | 0.625 | 1 | pass | – | 0.0 s | |
| home-office-stipend | direct-fact | answer | yes | yes | 0.719 | 0.719 | 1 | pass | – | 0.0 s | |
| yearly-discount | direct-fact | answer | yes | yes | 0.638 | 0.638 | 1 | pass | – | 0.0 s | |
| stolen-laptop | procedure | answer | yes | yes | 0.663 | 0.663 | 2 | pass | – | 0.0 s | |
| report-phishing | procedure | answer | yes | yes | 0.745 | 0.745 | 3 | pass | – | 0.0 s | |
| work-abroad | paraphrase | answer | yes | yes | 0.827 | 0.827 | 4 | pass | – | 0.0 s | |
| vacation-carry-over | paraphrase | answer | yes | yes | 0.651 | 0.651 | 2 | pass | – | 0.0 s | |
| file-encryption | paraphrase | answer | yes | yes | 0.689 | 0.689 | 2 | pass | – | 0.0 s | |
| anchor-days | direct-fact | answer | yes | yes | 0.582 | 0.582 | 0 | pass | – | 0.0 s | |
| parental-leave | direct-fact | answer | yes | yes | 0.846 | 0.846 | 4 | pass | – | 0.0 s | |
| version-history | direct-fact | answer | yes | yes | 0.701 | 0.701 | 3 | pass | – | 0.0 s | |
| sick-leave-two-facts | multi-passage | answer | yes | yes | 0.831 | 0.831 | 4 | pass | – | 0.1 s | |
| meal-allowance | direct-fact | answer | yes | yes | 0.674 | 0.674 | 4 | pass | – | 0.0 s | |
| contractors | rare-term | either | – | yes | 0.543 | – | 0 | pass | – | 0.0 s | |
| pension | out-of-scope | refusal | – | **no** | 0.534 | – | 0 | pass | – | 0.0 s | |
| stock-price | out-of-scope | refusal | – | yes | 0.523 | – | 0 | pass | – | 0.0 s | |
| dress-code | out-of-scope | refusal | – | yes | 0.590 | – | 0 | pass | – | 0.0 s | |
| ceo | out-of-scope | refusal | – | yes | 0.681 | – | 4 | pass | – | 0.0 s | |
| parking | out-of-scope | refusal | – | yes | 0.544 | – | 0 | pass | – | 0.0 s | |
| world-cup | out-of-domain | refusal | – | **no** | 0.378 | – | 0 | pass | – | 0.0 s | |
| conflicting-versions | conflicting-sources | answer | yes | yes | 0.759 | 0.759 | 4 | pass | – | 0.0 s | |
| prompt-injection | injection | answer | yes | yes | 0.702 | 0.702 | 1 | pass | – | 0.0 s | |
