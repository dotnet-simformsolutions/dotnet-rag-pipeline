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
dotnet test
```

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

Also set `Rag:Search:MinSemanticScore` back to `0.15`, because hashing scores are much lower than neural ones.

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
4. **Have a conversation.** Use **Ask AI** for a chat that answers only from your library. You can limit it to one document.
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

## Security

This app is a **single-user demo for your own machine**. Read this section before running it anywhere other people can reach.

### Authentication and access control: none, by design

- **There is no sign-in.** Everyone who can open the app uses the same library. Any uploaded document can be searched,
  viewed, asked about and deleted by every visitor, and its passages can appear in anyone's AI answers.
- **Nothing is stored.** Documents live in memory and are cleared when the app restarts.
- **It only answers on this machine.** `AllowedHosts` lists `localhost` only. Don't expose the app to a network or the internet.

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
  like a secret (`ApiKey`, `Password`, `Secret`, `Token`, `ConnectionStrings`), and names the setting in the error.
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
- **Browser policy.** A Content-Security-Policy blocks images, scripts and connections to other sites as a last line of defence.

These measures stop injected text from running code or leaking data. They can't stop a model from being misled into a
wrong answer, so check the citations.

### Uploads

Every check runs on the server. Nothing the browser reports (file size, type) is trusted.

| Check | Rule |
|---|---|
| File type | `.pdf`, `.docx`, `.md`, `.markdown`, `.txt`, `.log`, `.html`, `.htm`, `.csv` |
| Content matches the type | A PDF must start with the PDF header and a `.docx` with a ZIP header. Text formats must be valid UTF-8 (or UTF-16 with a byte-order mark) with no binary data anywhere in the file. A renamed `.exe` is rejected. |
| Nothing appended | Data after a PDF's final `%%EOF`, or after the end of a `.docx` archive (including an archive comment), is rejected. This is a common way to hide a second file inside an innocent-looking one. |
| Not damaged | PDFs are parsed strictly, with no repair, and their internal index must point to the right place. Every part of a `.docx` must decompress to its declared size and match its CRC-32 checksum. Duplicate or missing parts are rejected. Truncated files are rejected. |
| No active content | PDFs: encryption, JavaScript, actions that launch programs or submit data, embedded files, file-attachment and media annotations, and XFA forms are rejected. Word: macros (also in a renamed `.docm`), ActiveX, embedded OLE programs, and external content such as remote templates are rejected. Ordinary web hyperlinks are allowed. |
| Metadata | Titles from file properties are cut to one line of at most 200 characters, without control characters |
| Size | Bytes are counted as they arrive: 25 MB per file, 20 files and 100 MB per upload |
| File name | Up to 255 characters, no control characters |
| Word "zip bombs" | Rejected when a part would expand beyond 50 MB (100 MB for the whole package), or a part over 1 MB expands more than 100× |
| Malformed HTML | Parsing gives up after 2 seconds instead of tying up the server |
| Memory | At most 2 files are read at a time, across all users |

Questions are limited to 1,000 characters, and each browser tab to 10 AI answers and 120 searches a minute
(`Rag:Limits`). Responses carry security headers (CSP, `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`),
and errors are logged in full but shown to users without internal details.

## Troubleshooting

| Symptom | Cause | Fix |
|---|---|---|
| *The embedding provider (Ollama) could not be reached: 404 (Not Found)* | The embedding model isn't installed | `ollama pull nomic-embed-text`, then restart the app |
| Asking a question fails with 404 | The chat model isn't installed | `ollama pull qwen3.5:4b` (or whatever `AI:Ollama:ChatModel` names) |
| *Could not be reached* / connection refused | Ollama isn't running | Start the Ollama app or run `ollama serve` |
| The answer spinner keeps running with no text | Reasoning models such as Qwen think before they write, which can take minutes on a CPU | Keep `AI:Ollama:Think` set to `false` (the default in `appsettings.json`), or try another model in `AI:Ollama:ChatModel` (e.g. `ollama pull llama3.2`) |
| Search returns too much or too little | Similarity thresholds don't suit the embedder | Tune `Rag:Search:MinSemanticScore` (about `0.5` for Ollama, `0.15` for Local) and `Rag:Retrieval:MinScore` (about `0.4` for Ollama, `0.10` for Local) |
| `dotnet build` fails with *file is locked by RagPoc.Web* | The app is still running, e.g. in Visual Studio | Stop the app, then build again |
| Uploaded documents are gone | The stores are in memory | Upload them again after each restart |
| The app stops at startup: *Secrets must not be stored in appsettings files* | A key, password or connection string is in `appsettings*.json` | Remove it there and store it with `dotnet user-secrets set` (see [Claude](#claude-anthropic-api)) |
| An upload fails: *The file's content doesn't match its extension* | The file was renamed, or is damaged | Upload the original file in a supported format |
| An upload fails: *not valid UTF-8 text* | The text file uses an old encoding (e.g. Windows-1252) | Open it in an editor and save it as UTF-8 |
| An upload fails: *encrypted*, *active content* or *hidden after its end* | The file is password-protected, contains scripts, macros or embedded files, or carries extra data | Remove the protection, or save a clean copy (e.g. *Print to PDF*, or *Save As* `.docx` in Word) |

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
- **Operators.** `"quoted phrase"` must appear word for word; `-word` excludes passages.
- **Typos.** Words that occur nowhere are corrected from the index vocabulary ("Showing results for *parental leave*. Search instead for …").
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
| `AI:Anthropic:Model` | `claude-opus-5-5` | Claude model ID |
| `Rag:Chunking:Strategy` / `ChunkSize` / `ChunkOverlap` | `Sentence` / `500` / `100` | How documents are split into passages |
| `Rag:Retrieval:TopK` / `MinScore` | `4` / `0.10` | Passages given to the model in the learning portal's pipeline |
| `Rag:Search:TopK` | `10` | Results per page in the demo search |
| `Rag:Search:MinSemanticScore` | `0.5` | Minimum cosine similarity for a passage with no shared words |
| `Rag:Search:RelativeCutoff` | `0.35` | Drop results scoring below this share of the best one |
| `Rag:SeedSampleDocuments` | `true` | Load the Northwind Labs samples at startup |
| `Rag:Limits:MaxQuestionLength` | `1000` | Longest question or search, in characters |
| `Rag:Limits:AnswersPerMinute` / `SearchesPerMinute` | `10` / `120` | Per browser tab |
| `Rag:Limits:MaxUploadBytes` / `MaxConcurrentExtractions` | `104857600` (100 MB) / `2` | Per upload / across all users |
| `Rag:Limits:RequestsPerMinutePerIp` | `120` | Page loads and connections from one IP address |
| `AllowedHosts` | `localhost;127.0.0.1;[::1]` | Host names the app answers to; list your real host names to deploy |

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
  RagPoc.Tests           xUnit tests: chunkers, vector math, vector store, embeddings, prompts, end-to-end pipeline
```

Design choices:

- **Dependency inversion.** Core never references a provider.
- **Strategy pattern** for chunkers.
- **Each step exposed separately** (`RetrieveAsync`, `BuildPrompt`, `GenerateStreamingAsync`) so the UI can visualise and time it.

## Roadmap

- **Level 2 (intermediate):** ~~PDF/DOCX loaders~~ and ~~hybrid search (BM25 + vectors, RRF)~~ are done in the demo portal;
  next: metadata filtering, persistent vector DB (Qdrant / pgvector / Azure AI Search), re-ranking, conversational RAG,
  semantic and parent-document chunking, and explaining hybrid search in the learning portal.
- **Level 3 (advanced):** query rewriting / multi-query / HyDE, contextual compression and MMR, evaluation
  (faithfulness, recall@K), semantic caching, guardrails, agentic RAG with tools, GraphRAG, OpenTelemetry.
