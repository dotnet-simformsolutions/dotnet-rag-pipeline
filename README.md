# RAG.NET: Retrieval-Augmented Generation POC in .NET

A proof-of-concept that implements a RAG pipeline in clean, provider-agnostic C#. One Blazor app hosts two portals
that share the same knowledge base:

| Portal | URL | For |
|---|---|---|
| **Demo: Knowledge Hub** | `/` (opens at startup) | Showing RAG as a product: upload documents, search them precisely, ask questions with cited answers |
| **Learning portal** | `/learn` (the **Learning portal** button in the demo's top bar) | Understanding RAG: every concept explained, with labs that visualise each step |

> **Level 1: Basics.** Ingestion, chunking, embeddings, vector search, prompt augmentation and streaming generation.
> The demo adds hybrid search (BM25 + vectors) and PDF / Word / HTML / CSV document loaders on top.

## Quick start

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
cd src/RagPoc.Web
dotnet run
```

Open http://localhost:5245 for the demo, or http://localhost:5245/learn for the learning portal. The app runs
**fully offline by default**, with no API keys and no model downloads. Five sample documents (a fictional company,
"Northwind Labs") are indexed at startup.

Run the tests:

```bash
dotnet test
```

## Demo portal (`/`)

| Page | What it does |
|---|---|
| **Search** (`/`) | Search-as-you-type over every passage. Hybrid, Keyword or Semantic mode; highlighted snippets centred on the match; matched and missing words per result; "Why this result?" (BM25 rank, vector rank, coverage, phrase); filter by document; "Get an AI answer" for the current results. The query lives in the URL, so results can be shared and Back works. |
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

## Providers

The pipeline depends only on `IEmbeddingGenerator` and `IChatClient` from **Microsoft.Extensions.AI**.
You choose the providers in `src/RagPoc.Web/appsettings.json` (section `AI`):

| Setting | Options |
|---|---|
| `EmbeddingProvider` | `Local` (offline feature hashing, lexical) · `Ollama` (e.g. `nomic-embed-text`, semantic) |
| `ChatProvider` | `Offline` (extractive, no LLM) · `Ollama` (e.g. `llama3.2`) · `Anthropic` (Claude, `claude-opus-5-5`) |

**Ollama** (free, local): install from https://ollama.com, then run `ollama pull nomic-embed-text` and `ollama pull llama3.2`.
Set both providers to `Ollama`. Raise `Rag:Retrieval:MinScore` to about `0.4` and `Rag:Search:MinSemanticScore` to about `0.5`,
because neural similarity scores are higher than lexical ones.

**Claude**: set the `ANTHROPIC_API_KEY` environment variable, or use a user-secret:

```bash
cd src/RagPoc.Web
dotnet user-secrets init
dotnet user-secrets set "AI:Anthropic:ApiKey" "sk-ant-..."
```

Then set `"ChatProvider": "Anthropic"`. Anthropic has no embedding API, so pair Claude with `Local` or `Ollama` embeddings.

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
