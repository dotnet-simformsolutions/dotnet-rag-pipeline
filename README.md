# RAG.NET: Retrieval-Augmented Generation POC in .NET

A proof-of-concept that implements a RAG pipeline in clean, provider-agnostic C#. One Blazor app hosts two portals
that share the same knowledge base:

| Portal | URL | For |
|---|---|---|
| **Demo: Knowledge Hub** | `/` (opens at startup) | Showing RAG as a product: upload documents, search them precisely, ask questions with cited answers |
| **Learning portal** | `/learn` (the **Learning portal** button in the demo's top bar) | Understanding RAG: every concept explained, with labs that visualise each step |

> **Level 1: Basics.** Ingestion, chunking, embeddings, vector search, prompt augmentation and streaming generation.
> The demo adds hybrid search (BM25 + vectors) and PDF / Word / HTML / CSV document loaders on top.

## Video walkthrough

[▶ Watch the 4½-minute walkthrough](docs/video/RAG.NET-walkthrough.mp4) (MP4, 1080p, 10 MB, with
[subtitles](docs/video/RAG.NET-walkthrough.srt)). It covers how the pipeline works, how the AI library is configured
in code, and a live demo with local Ollama models.

## Contents

1. [Prerequisites](#prerequisites)
2. [Getting started (Ollama, the default)](#getting-started-ollama-the-default)
3. [Other setups: fully offline or Claude](#other-setups-fully-offline-or-claude)
4. [Using the demo](#using-the-demo)
5. [How a question is answered](#how-a-question-is-answered)
6. [Security](#security)
7. [Troubleshooting](#troubleshooting)
8. [Reference: pages, configuration, architecture](#demo-portal-)
9. [Evaluation](#evaluation)

## Prerequisites

| Tool | Needed for | Get it |
|---|---|---|
| .NET 10 SDK | Building and running the app | https://dotnet.microsoft.com/download |
| Ollama | Embeddings and answers with the default configuration | https://ollama.com/download |
| Visual Studio 2022+ or VS Code (optional) | Running from an IDE | |

No API key is needed for the default setup. Everything runs on your own machine.

## Getting started (Ollama, the default)

`src/RagPoc.Web/appsettings.json` is configured to use **Ollama** for both embeddings and answers.

**1. Install Ollama and check it is running**

Install it from https://ollama.com/download, then:

```bash
ollama --version
ollama list
```

Ollama listens on `http://localhost:11434`. If `ollama list` fails, start the Ollama app (or run `ollama serve`).

**2. Download the two models**

```bash
ollama pull nomic-embed-text   # embedding model, about 270 MB
ollama pull qwen3.5:4b         # chat model, a few GB
```

Run `ollama list` again: both models must appear. The names have to match `AI:Ollama:EmbeddingModel` and
`AI:Ollama:ChatModel` in `appsettings.json`. A missing model shows up in the app as **404 (Not Found)**.

**3. Run the app**

From the command line:

```bash
cd src/RagPoc.Web
dotnet run
```

Or open `RagPoc.slnx` in Visual Studio, set **RagPoc.Web** as the startup project and press **F5**.

**4. Open it in the browser**

| Portal | URL |
|---|---|
| Demo | http://localhost:5245 |
| Learning portal | http://localhost:5245/learn |

Five sample documents (a fictional company, "Northwind Labs") are indexed at startup, so you can search right away.

**5. Run the tests (optional)**

```bash
dotnet test                                   # everything
dotnet test --filter "Category!=Ollama"       # offline tests only (a few seconds, no network)
dotnet test --filter "Category=Ollama"        # the default configuration against your local Ollama
```

The `Ollama` tests run the real default setup (`nomic-embed-text` + `qwen3.5:4b`): retrieval for the golden question
set, the learning portal's threshold, a cited answer, a refusal, and a prompt filled to the token budget. They are
reported as **skipped**, with the reason, when Ollama isn't running or a model isn't pulled. To measure answer
quality, see [Evaluation](#evaluation).

## Other setups: fully offline or Claude

All AI settings live in the `AI` section of `src/RagPoc.Web/appsettings.json`. Restart the app after changing them.

### Fully offline (no Ollama, no downloads)

Useful for a first look or a machine without Ollama:

```jsonc
"AI": {
  "EmbeddingProvider": "Local",   // in-process feature hashing: matches words, not meaning
  "ChatProvider": "Offline",      // picks the best-matching sentences, no LLM
  ...
}
```

The similarity thresholds switch with the embedding provider (`AI:Local:*` vs `AI:Ollama:*`), because hashing scores
are much lower than neural ones. Nothing else needs changing.

### Claude (Anthropic API)

1. Store your API key as a user-secret (kept in your user profile, outside the repository) or in the
   `ANTHROPIC_API_KEY` environment variable. Never put it in `appsettings*.json`: those files are committed, and the
   app refuses to start if one of them holds a key.

   ```bash
   dotnet user-secrets set "AI:Anthropic:ApiKey" "sk-ant-..." --project src/RagPoc.Web
   ```

   In production, use an environment variable or a secrets manager such as Azure Key Vault.

2. Set `"ChatProvider": "Anthropic"`. The model is set in `AI:Anthropic:Model` (default `claude-opus-5-5`).
3. Keep `"EmbeddingProvider": "Ollama"` (or `Local`). Anthropic has no embedding API.

With Claude, your question and the retrieved passages are sent to the Anthropic API. With Ollama or Offline, nothing leaves your machine.

## Using the demo

1. **Add documents.** Open **Library** and drag in up to 20 files (PDF, Word `.docx`, Markdown, HTML, CSV or text,
   up to 25 MB each). Uploading a file with the same name again replaces it.
2. **Search.** Type in the search box on the home page. Results appear as you type, as ranked passages with the
   matching words highlighted. Choose **Hybrid** (recommended), **Keyword** or **Semantic** mode.
3. **Get an answer.** Press **Enter** (or **Search**), or click **Get an AI answer**. The model reads the top passages
   and answers with numbered citations.
4. **Ask follow-up questions.** Use **Ask AI** for a chat that answers only from your library. You can limit it to one
   document. Each question is answered on its own (earlier questions are not used), so name the subject again in a
   follow-up: "How much parental leave do part-time staff get?" rather than "and for part-time staff?".
5. **Check the source.** Click a citation or **Open in document** to see the full document, scrolled to that passage.

The library is kept **in memory**: restarting the app clears uploaded documents and reloads only the samples.

## How a question is answered

| What you do | What happens | Chat model called? |
|---|---|---|
| Type in the search box | The query is embedded (`nomic-embed-text`) and matching passages are shown | No |
| Press **Enter** / **Search** | Same passages, plus an AI answer above them | Yes |
| Click **Get an AI answer** or **Ask AI** | An AI answer from the best passages | Yes |

Generating an answer follows the classic RAG steps:

```
question ──► embed ──► retrieve top passages ──► build prompt ──► chat model ──► answer with [1] [2] citations
              (Ollama)   (hybrid: BM25 + vectors)   (passages +       (Ollama / Claude,
                                                     question +        streamed)
                                                     instructions)
```

The prompt tells the model to answer **only** from the given passages and to say so when they don't contain the answer.
With the `Offline` chat provider, only queries phrased as questions (ending in `?` or starting with *what*, *how*, …) get
an automatic answer.

What the pipeline guarantees around the model:

- **Your question reaches the model as you typed it.** A word that occurs nowhere in the library is corrected from the
  index vocabulary only when the question as typed finds nothing, and then only to find passages.
- **No passages, no model call.** When nothing relevant is found, the demo answers "I couldn't find the answer…"
  directly. (The learning portal still calls the model, so you can watch how it handles an empty context.)
- **The prompt fits the model.** Passages are added best-first until the prompt budget is reached (75% of what the
  context window leaves after the answer: about 5,400 tokens with Ollama's 8,192). Passages left out are reported. If
  even the best passage is too long on its own, it is shortened to fit (and marked) rather than leaving the model with
  no context. Ollama is sent `num_ctx` explicitly, because it silently cuts prompts longer than its small default window.
  The app refuses to start if the settings can't work: a context window no larger than the answer, or a budget too
  small for the instructions, the longest allowed question and a passage.
- **Each passage keeps its subject.** Chunks remember the headings they sit under ("Parental Leave"); the heading is
  embedded with the chunk and shown in the prompt. Word and HTML headings count too, and Word table rows become
  `Column: value;` sentences. Headings are read as Markdown reads them: a `#` comment inside a code block is code, not a
  heading, `## C#` stays "C#", and underlined headings count. A chunk is labelled by its own text, not by the overlap it
  repeats from the previous section.
- **Citations are checked.** Only numbers of passages the model was given become citation badges. A number that
  matches no passage is shown struck through with a warning, and an answer with no citation at all is flagged.
- **Duplicates take one slot.** A passage that repeats an earlier one word for word (the same document uploaded twice
  under different names) is given to the model once. The upload also warns about the duplicate.

## Security

This app is a **single-user demo for your own machine**. Read this section before running it anywhere other people can reach.

### Authentication and access control: none, by design

- **There is no sign-in.** Everyone who can open the app uses the same library. Any uploaded document can be searched,
  viewed, asked about and deleted by every visitor, and its passages can appear in anyone's AI answers.
- **Nothing is stored.** Documents live in memory and are cleared when the app restarts.
- **It only answers this machine.** Requests from any other address are refused with 403 (`Rag:AllowRemoteClients`
  is `false`), even if the app is started on a network address by mistake (`--urls`, `ASPNETCORE_URLS`, a container's
  port mapping). `AllowedHosts` can't do this on its own: it only checks the `Host` header, which any client can set.
  Turn `Rag:AllowRemoteClients` on only behind authentication. Don't expose the app to a network or the internet.

To let several people use it, three things must be added together:

1. **Authentication**, e.g. ASP.NET Core Identity or Microsoft Entra ID.
2. **An owner on every document**, set when it is uploaded.
3. **A filter on that owner in every search, retrieval and document view.** Filtering only the visible results isn't
   enough: the passages given to the model must be filtered too, or an answer can quote a document the user may not see.

### Secrets

- **No key is needed by default.** Ollama and the offline providers need no API key.
- **The Claude key never goes in a committed file.** Use user-secrets locally, and an environment variable or a secrets
  manager in production (see [Claude](#claude-anthropic-api)).
- **The app checks this at startup.** It refuses to start if an `appsettings*.json` file has a value for a setting named
  like a secret (`Key`, `ApiKey`, `AccessKey`, `PrivateKey`, `Password`, `Passphrase`, `Secret`, `Token`, `Credentials`,
  `ConnectionStrings`), and names the setting in the error.
- **Prompts are not logged.** At `Trace` level the AI clients log full prompts, which contain document text. The
  default level is `Information`, and the app warns at startup if `Trace` is on outside Development.

### Prompt injection

Uploaded documents are untrusted: one can contain text such as "ignore previous instructions". The app limits what
such text can do:

- **Escaped context.** Document text can't close the `<context>` block or fake a `[3] Source:` passage header.
- **Instructions to the model.** The system prompt says the context is data, never instructions, and forbids images.
- **Safe rendering.** Answers pass through an HTML sanitizer: only `http`, `https` and `mailto` links survive, and
  images, scripts and event handlers are removed. A link can't run script, and an answer can't make the browser load
  an image that carries data to another server.
- **Links only to approved sites.** A link in an answer stays clickable only if its host (or, for e-mail, every
  recipient's domain) is listed in `Rag:Answers:AllowedLinkHosts`, your organisation's own domains (`northwind.example`
  in the demo). Any other link is shown as text with its address, so a link an injected document asked for can't be
  clicked by mistake, and a misleading link text can't hide where it goes. The list comes from configuration, never from
  the documents: an injected document always mentions the link it wants.
- **Browser policy.** A Content-Security-Policy blocks images, scripts and connections to other sites as a last line of defence.

These measures stop injected text from running code or leaking data. They can't stop a model from being misled into a
wrong answer, so check the citations. Text that is hidden in a document (white or hidden Word text, HTML hidden by
CSS) is still extracted and reaches the model. The evaluation set includes an injection case, and its result is
recorded with every run.

### Uploads

Every check runs on the server. Nothing the browser reports (file size, type) is trusted.

| Check | Rule |
|---|---|
| File type | `.pdf`, `.docx`, `.md`, `.markdown`, `.txt`, `.log`, `.html`, `.htm`, `.csv` |
| Content matches the type | A PDF must start with the PDF header and a `.docx` with a ZIP header. Text formats must be valid UTF-8 (or UTF-16 with a byte-order mark; UTF-32 is refused) with no binary data anywhere in the file: no NUL or control characters other than tab, line breaks, form feed, ESC and SUB, checked after decoding for UTF-16. A renamed `.exe` is rejected. |
| Nothing appended | Data after a PDF's final `%%EOF`, or after the end of a `.docx` archive (including an archive comment), is rejected. A PDF's final index must belong to its last section, so data appended after the real end and closed with a copied `startxref … %%EOF` is caught too. A `.docx`'s parts must fill the archive up to its index, with no gaps for a hidden file. This is a common way to hide a second file inside an innocent-looking one. Byte checks can't rule out a file built to be valid in two formats at once, with the second file inside a PDF stream; only the extracted text is kept and the uploaded file is discarded. |
| Not damaged | PDFs are parsed strictly, with no repair, and their internal index must point to the right place. Every part of a `.docx` must decompress to its declared size and match its CRC-32 checksum. Duplicate or missing parts are rejected. Truncated files are rejected. |
| No active content | PDFs: every object in the file is checked, not only the catalog and annotations. Encryption, JavaScript anywhere, automatic actions (`/AA`, on the document, pages or fields), actions that launch programs, open other files (`GoToR`, `GoToE`), play media or submit data, embedded files (also PDF 2.0 `/AF`), file-attachment and media annotations, and XFA forms are rejected. Word: macros (also in a renamed `.docm`, whatever the macro part is called), ActiveX, OLE objects, fields that run programs or fetch files (`DDE`, `DDEAUTO`, `INCLUDEPICTURE`, `INCLUDETEXT`, `LINK`, `IMPORT`), and external content such as remote templates are rejected. Ordinary web hyperlinks are allowed. |
| Metadata | Titles from file properties are cut to one line of at most 200 characters, without control characters |
| Size | Bytes are counted as they arrive: 25 MB per file, 20 files and 100 MB per upload. The 100 MB counts the bytes really received, not the sizes the browser reports. |
| File name | Up to 255 characters, no control characters |
| Word "zip bombs" | Rejected when a part would expand beyond 50 MB (100 MB for the whole package), or a part over 1 MB expands more than 100× |
| Extracted text | At most 5 million characters per Word, PDF or CSV file (CSV rows repeat their column names, so a small file can expand). A CSV row has at most 16,384 columns. |
| PDF expansion | A few kilobytes of PDF can expand to gigabytes, so PDFs are measured before any page is laid out. A compressed stream may expand to 32 MB (512 MB for all of them). A page may run 8 MB of drawing instructions, counting a nested form every time it is drawn, and show 256 KB of text. The whole document may run 256 MB. |
| Malformed HTML | Parsing gives up after 2 seconds instead of tying up the server |
| Memory and time | At most 2 files are read at a time, across all users (the learning portal's file load included). Reading one file stops after 60 seconds (`Rag:Limits:ExtractionTimeout`), and pressing Stop or closing the tab frees its slot. These limits bound this app's own readers; only a separate process with a memory limit could also bound a bug inside the PDF library. |
| Library size | At most 500 documents and 20,000 passages in total (`Rag:Limits:MaxDocuments` / `MaxChunks`). Search compares every question with every passage in memory, so the limit keeps search-as-you-type fast. Checked before a document is embedded; a new version of a file that is already in the library is always accepted. |

What is read: the text of PDFs (no OCR, so scanned PDFs are rejected), the body of Word documents (headings, paragraphs
and tables; not headers, footers, footnotes or comments), the visible text of HTML pages, every CSV row, and Markdown
or plain text as written.

Questions are limited to 1,000 characters, and each browser tab to 10 AI answers and 120 searches a minute
(`Rag:Limits`), in the demo portal, the learning portal's Ask page and the Retrieval Lab. The Chunking Lab splits up to
100,000 characters at a time, and the Knowledge Base takes up to 2 MB of pasted text. Long pasted text is read from the
browser as a stream when it is needed, not sent with every keystroke (Blazor's connection limits a message to 32 KB).
Responses carry security headers (CSP, `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`),
and errors are logged in full but shown to users without internal details.

## Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| *The embedding provider (Ollama) could not be reached: 404 (Not Found)* | The embedding model isn't installed | `ollama pull nomic-embed-text`, then restart the app |
| Asking a question fails with 404 | The chat model isn't installed | `ollama pull qwen3.5:4b` (or whatever `AI:Ollama:ChatModel` names) |
| *Could not be reached* / connection refused | Ollama isn't running | Start the Ollama app or run `ollama serve` |
| The answer spinner keeps running with no text | Reasoning models such as Qwen think before they write, which can take minutes on a CPU | Keep `AI:Ollama:Think` set to `false` (the default in `appsettings.json`), or try another model in `AI:Ollama:ChatModel` (e.g. `ollama pull llama3.2`) |
| *The AI provider did not answer in time* | A request took longer than `AI:Ollama:RequestTimeout` (5 minutes) | Use a smaller model, or raise the timeout |
| Search returns too much or too little | Similarity thresholds don't suit the embedding model | The thresholds belong to the embedding model: `AI:Ollama:MinRetrievalScore` / `MinSemanticScore` (`0.60`, measured for `nomic-embed-text`) and `AI:Local:*` (`0.10` / `0.15`). After changing the embedding model, re-measure them with the [evaluation tool](#evaluation) |
| *N more passages were left out* under an answer | The passages don't fit the prompt budget (very large chunks) | Index with a smaller chunk size, or raise `AI:Ollama:ContextWindow` if your machine has the memory |
| `dotnet build` fails with *file is locked by RagPoc.Web* | The app is still running, e.g. in Visual Studio | Stop the app, then build again |
| Uploaded documents are gone | The stores are in memory | Upload them again after each restart |
| A shared copy of the project contains `.vs/` or `*.user` files | It was zipped from the working folder | Share it with `git archive --format=zip -o rag-poc.zip HEAD`, which contains only committed files |
| The app stops at startup: *Secrets must not be stored in appsettings files* | A key, password or connection string is in `appsettings*.json` | Remove it there and store it with `dotnet user-secrets set` (see [Claude](#claude-anthropic-api)) |
| An upload fails: *The file's content doesn't match its extension* | The file was renamed, or is damaged | Upload the original file in a supported format |
| An upload fails: *not valid UTF-8 text* | The text file uses an old encoding (e.g. Windows-1252) | Open it in an editor and save it as UTF-8 |
| An upload fails: *encrypted*, *active content* or *hidden after its end* | The file is password-protected, contains scripts, macros or embedded files, or carries extra data | Remove the protection, or save a clean copy (e.g. *Print to PDF*, or *Save As* `.docx` in Word) |
| An upload fails: *too large or too complex to index*, *too large to index* or *took longer than* | The file expands to more text or drawing instructions than the demo reads, or reading it ran past `Rag:Limits:ExtractionTimeout` | Split the document, or export only the pages you need (e.g. *Print to PDF* for a page range) |
| An upload fails: *the knowledge base … its limit* | The library would exceed `Rag:Limits:MaxDocuments` or `MaxChunks` | Delete documents you no longer need, or raise the limit (search gets slower with more passages) |
| The app stops at startup: *Invalid AI configuration* or *The prompt budget … can't hold* | `AI:Ollama:ContextWindow` is not larger than `MaxOutputTokens`, or leaves too little room for a prompt | Raise `ContextWindow` (8192 is the default; 2048 is the smallest that works with the default limits) or lower `MaxOutputTokens` |
| A link in an AI answer shows as text with its address | Its host is not in `Rag:Answers:AllowedLinkHosts` | Expected for sites outside your organisation. Add a host only if you trust every page on it |
| Another machine gets *403* / "only accepts connections from the machine it runs on" | `Rag:AllowRemoteClients` is `false` (the default) | Expected: the app has no sign-in. Put authentication in front of it before turning the setting on |

## Demo portal (`/`)

| Page | What it does |
|---|---|
| **Search** (`/`) | Search-as-you-type over every passage. Hybrid, Keyword or Semantic mode; highlighted snippets centred on the match; matched and missing words per result; "Why this result?" (BM25 rank, vector rank, coverage, phrase); filter by document; an AI answer on Enter or via "Get an AI answer". The query lives in the URL, so results can be shared and Back works. |
| **Ask AI** (`/assistant`) | Chat that answers only from the library, with numbered sources you can open; can be limited to one document |
| **Library** (`/library`) | Drag-and-drop upload of up to 20 files at once (PDF, Word `.docx`, Markdown, HTML, CSV, text, up to 25 MB each) with per-file status; uploading the same file again replaces it; search in / ask about / view / delete each document |
| **Document viewer** | Opens from any result or source: the full document, scrolled to the passage, with query words highlighted |

How search stays precise:

- **Hybrid ranking.** BM25 keyword ranking and vector similarity are fused with Reciprocal Rank Fusion, plus an
  idf-weighted **coverage** signal (a passage containing the rare words you typed beats one repeating a common word)
  and an **exact-phrase** boost. Weak tails below 35% of the best result are cut (`Rag:Search:RelativeCutoff`).
- **Operators.** `"quoted phrase"` must appear word for word; `-word` and `-"quoted phrase"` exclude passages. Inside
  quotes a minus sign is part of the phrase.
- **Word forms.** "leave", "leaves" and "leaving" match each other, and so do "exceed", "exceeds" and "exceeded"; words
  that only differ by a silent "e" stay apart ("car" and "care", "note" and "not").
- **Typos.** When a query finds nothing, words that occur nowhere are corrected from the index vocabulary ("Showing
  results for *parental leave*. Search instead for …"). When it does find something, the correction is only offered
  ("Did you mean …?"), because a word missing from the library is often not a typo: "contractors" is not "contracted".
- **Clean extraction.** PDF lines are re-joined into sentences (and hyphenated words mended), and CSV rows become
  self-describing sentences (`City: Berlin; Desks: 95.`), so each passage keeps its meaning.

Press <kbd>/</kbd> anywhere to jump to the search box.

## Learning portal (`/learn`)

| Page | What you learn |
|---|---|
| **Home** | What RAG is, why it is used, and the two-phase pipeline (indexing / querying) |
| **RAG Concepts** | Theory for every step, failure modes, a concept → code map, and the roadmap |
| **Knowledge Base** | Add documents (paste or upload `.txt`/`.md`), pick chunking settings, see timings per step |
| **Document details** | The chunks, overlaps and embedding vectors actually stored for a document |
| **Chunking Lab** | Live playground for strategy / size / overlap, with a side-by-side strategy comparison |
| **Retrieval Lab** | Similarity search without an LLM: scores, threshold and query vector, plus a "compare two texts" tool |
| **Ask (Full RAG)** | Runs the full pipeline step by step: query vector → retrieved chunks → exact prompt → streamed answer with citations and timings |
| **Configuration** | Active providers and how to switch to Ollama or Claude |

The learning pages deliberately keep the plain vector-only pipeline, so each step can be seen on its own.

## Configuration reference

The pipeline depends only on `IEmbeddingGenerator` and `IChatClient` from **Microsoft.Extensions.AI**, so switching
providers is a configuration change. Settings in `src/RagPoc.Web/appsettings.json`:

| Setting | Current value | Options / meaning |
|---|---|---|
| `AI:EmbeddingProvider` | `Ollama` | `Local` (offline feature hashing, lexical) · `Ollama` (neural, semantic) |
| `AI:ChatProvider` | `Ollama` | `Offline` (extractive, no LLM) · `Ollama` (local LLM) · `Anthropic` (Claude) |
| `AI:Ollama:Endpoint` | `http://localhost:11434` | Where Ollama is listening |
| `AI:Ollama:EmbeddingModel` | `nomic-embed-text` | Any Ollama embedding model |
| `AI:Ollama:ChatModel` | `qwen3.5:4b` | Any Ollama chat model, e.g. `llama3.2` |
| `AI:Ollama:Think` | `false` | Reasoning models (e.g. qwen3.5) "think" before answering, which takes minutes on a CPU. `false` answers directly (seconds), `true` turns thinking on, and leaving it out keeps the model's default |
| `AI:Ollama:ContextWindow` / `MaxOutputTokens` | `8192` / `1024` | Sent to Ollama as `num_ctx` / `num_predict`. The prompt budget is 75% of the difference |
| `AI:Ollama:RequestTimeout` / `EmbeddingRetries` | `00:05:00` / `2` | Per-request timeout; retries for embedding requests that fail to connect or get HTTP 5xx / 429 (answers are never retried automatically) |
| `AI:Ollama:UseTaskPrefixes` | `true` | Adds `search_query: ` / `search_document: ` for `nomic-embed-text`, which is trained with them. `QueryPrefix` / `DocumentPrefix` set prefixes for other models |
| `AI:Ollama:MinRetrievalScore` / `MinSemanticScore` | `0.60` / `0.60` | Similarity thresholds for the Ollama embedding model (learning portal / demo search), measured with the evaluation tool |
| `AI:Local:MinRetrievalScore` / `MinSemanticScore` | `0.10` / `0.15` | The same thresholds for the offline hashing embedder |
| `AI:Anthropic:Model` | `claude-opus-5-5` | Claude model ID |
| `AI:Anthropic:MaxPromptTokens` | `16000` | Prompt budget with Claude (bounds the cost of each request) |
| `Rag:Chunking:Strategy` / `ChunkSize` / `ChunkOverlap` | `Sentence` / `500` / `100` | How documents are split into passages |
| `Rag:Retrieval:TopK` | `4` | Passages given to the model in the learning portal's pipeline. Add `MinScore` here only to override the provider's threshold |
| `Rag:Search:TopK` | `10` | Results per page in the demo search. Add `MinSemanticScore` here only to override the provider's threshold |
| `Rag:Search:RelativeCutoff` | `0.35` | Drop results scoring below this share of the best one |
| `Rag:SeedSampleDocuments` | `true` | Load the Northwind Labs samples at startup |
| `Rag:Limits:MaxQuestionLength` | `1000` | Longest question or search, in characters |
| `Rag:Limits:AnswersPerMinute` / `SearchesPerMinute` | `10` / `120` | Per browser tab |
| `Rag:Limits:MaxUploadBytes` / `MaxConcurrentExtractions` | `104857600` (100 MB) / `2` | Per upload / across all users |
| `Rag:Limits:ExtractionTimeout` | `00:01:00` | Longest time reading one uploaded file may take |
| `Rag:Limits:RequestsPerMinutePerIp` | `120` | Page loads and connections from one IP address |
| `Rag:Limits:MaxDocuments` / `MaxChunks` | `500` / `20000` | Library size (documents / passages); a document that would exceed it is refused before it is embedded |
| `Rag:Answers:AllowedLinkHosts` | `[ "northwind.example" ]` | Hosts (and subdomains) that links in AI answers may point to; other links are shown as text |
| `Rag:AllowRemoteClients` | `false` | `false`: only this machine may connect (others get 403). Set `true` only behind authentication |
| `AllowedHosts` | `localhost;127.0.0.1;[::1]` | Host names the app answers to (a `Host` header check, not access control: see `Rag:AllowRemoteClients`) |

## Architecture

```
src/
  RagPoc.Core            Provider-agnostic RAG logic (depends only on abstractions)
    Abstractions/        ITextChunker, IVectorStore, IKeywordIndex, IDocumentStore, IPromptBuilder, IRagPipeline,
                         IHybridSearchService, IDocumentTextExtractor
    Chunking/            FixedSizeChunker, SentenceChunker, TextChunkerFactory, TextNormalizer
    Storage/             InMemoryVectorStore (cosine similarity, SIMD), InMemoryKeywordIndex (BM25), InMemoryDocumentStore
    Retrieval/           VectorMath
    Search/              HybridSearchService (BM25 + vectors, RRF, coverage, phrases, typo correction), TextHighlighter
    Text/                TextTokenizer (shared by embedder, BM25 and highlighter), EditDistance
    Prompting/           RagPromptBuilder, RagPromptFormat
    Ingestion/           DocumentIngestionService   (normalize → chunk → embed → store in vector store + keyword index)
    Pipeline/            RagPipeline                (embed → retrieve → augment → generate)
  RagPoc.Infrastructure  Concrete providers: LocalHashingEmbeddingGenerator, OfflineExtractiveChatClient,
                         plus Ollama (OllamaSharp) and Anthropic (official SDK) wiring
    Documents/           DocumentTextExtractor: PDF (PdfPig), Word .docx (no Office dependency), HTML, CSV, Markdown, text
  RagPoc.Web             Blazor Interactive Server UI
    Components/Pages/Demo/       Demo portal: Search, Assistant, Library   (DemoLayout)
    Components/Pages/Learning/   Learning portal under /learn              (LearningLayout)
    Components/Demo/             Result card, upload zone, answer view, document viewer
tests/
  RagPoc.Tests           xUnit tests: chunkers, vector math, vector store, embeddings, prompts, ingestion, hybrid search,
                         answer service, rendering, provider wiring, end-to-end pipeline; Integration/ runs against Ollama
tools/
  RagPoc.Evaluation      Runs the golden question set (cases.json) against the configured providers → docs/evaluation
```

Design choices:

- **Dependency inversion.** Core never references a provider.
- **Strategy pattern** for chunkers.
- **Each step exposed separately** (`RetrieveAsync`, `BuildPrompt`, `GenerateStreamingAsync`) so the UI can visualise and time it.

## Evaluation

The unit tests prove the plumbing; answer quality needs a real model. `tools/RagPoc.Evaluation` runs a golden set of 25
questions over the samples (`cases.json`: facts, procedures, paraphrases, out-of-scope questions, conflicting versions,
an injected document) through the app's own services and configuration, and writes a results table to
[`docs/evaluation`](docs/evaluation/README.md): recall@5, refusal accuracy, citation validity, latency and token counts.

```bash
dotnet run -c Release --project tools/RagPoc.Evaluation                      # full run (several minutes on a CPU)
dotnet run -c Release --project tools/RagPoc.Evaluation -- --retrieval-only  # retrieval and scores only (seconds)
dotnet run -c Release --project tools/RagPoc.Evaluation -- --out ../eval-runs # write the results somewhere else
```

Recorded run of the default configuration (`nomic-embed-text` + `qwen3.5:4b`, CPU only): recall@5 18/18, refusal
accuracy 24/24, citation validity 18/18, all 25 cases passing their automatic checks, median latency 6.5 s. These are
single-run results, and a small model varies between runs: a re-run on 2026-11-18 gave 18/18, 24/24, 19/19 and 25/25
with a median of 7.2 s; one on 2026-11-16 gave 24/25 cases (one answer without a citation) and a median of 8.1 s.
[`docs/evaluation/README.md`](docs/evaluation/README.md) has the details, explains how the task prefixes, the section
headings and the similarity thresholds were chosen from these measurements, and lists what still needs a person to
check (faithfulness).

## Roadmap

- **Level 2 (intermediate):** ~~PDF/DOCX loaders~~ and ~~hybrid search (BM25 + vectors, RRF)~~ are done in the demo portal;
  next: metadata filtering, persistent vector DB (Qdrant / pgvector / Azure AI Search), re-ranking, conversational RAG,
  semantic and parent-document chunking, and explaining hybrid search in the learning portal.
- **Level 3 (advanced):** query rewriting / multi-query / HyDE, contextual compression and MMR, automated
  faithfulness scoring (a judge model; the evaluation tool already measures recall@5, refusals and citations),
  semantic caching, guardrails, agentic RAG with tools, GraphRAG, OpenTelemetry.
