# RAG.NET: Retrieval-Augmented Generation POC in .NET

A learning proof-of-concept that implements a RAG pipeline in clean, provider-agnostic C#.
A Blazor UI visualises and explains every step.

> **Level 1: Basics.** Ingestion, chunking, embeddings, vector search, prompt augmentation and streaming generation.
> Later levels will add intermediate and advanced techniques (see the roadmap).

## Quick start

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
cd src/RagPoc.Web
dotnet run
```

Open http://localhost:5245. The app runs **fully offline by default**, with no API keys and no model downloads.
Five sample documents (a fictional company, "Northwind Labs") are indexed at startup.

Run the tests:

```bash
dotnet test
```

## What the UI shows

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

## Providers

The pipeline depends only on `IEmbeddingGenerator` and `IChatClient` from **Microsoft.Extensions.AI**.
You choose the providers in `src/RagPoc.Web/appsettings.json` (section `AI`):

| Setting | Options |
|---|---|
| `EmbeddingProvider` | `Local` (offline feature hashing, lexical) · `Ollama` (e.g. `nomic-embed-text`, semantic) |
| `ChatProvider` | `Offline` (extractive, no LLM) · `Ollama` (e.g. `llama3.2`) · `Anthropic` (Claude, `claude-opus-5-5`) |

**Ollama** (free, local): install from https://ollama.com, then run `ollama pull nomic-embed-text` and `ollama pull llama3.2`.
Set both providers to `Ollama`. Raise `Rag:Retrieval:MinScore` to about `0.4`, because neural similarity scores are higher than lexical ones.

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
    Abstractions/        ITextChunker, IVectorStore, IDocumentStore, IPromptBuilder, IRagPipeline
    Chunking/            FixedSizeChunker, SentenceChunker, TextChunkerFactory, TextNormalizer
    Storage/             InMemoryVectorStore (cosine similarity, SIMD), InMemoryDocumentStore
    Retrieval/           VectorMath
    Prompting/           RagPromptBuilder, RagPromptFormat
    Ingestion/           DocumentIngestionService   (normalize → chunk → embed → store)
    Pipeline/            RagPipeline                (embed → retrieve → augment → generate)
  RagPoc.Infrastructure  Concrete providers: LocalHashingEmbeddingGenerator, OfflineExtractiveChatClient,
                         plus Ollama (OllamaSharp) and Anthropic (official SDK) wiring
  RagPoc.Web             Blazor Interactive Server UI
tests/
  RagPoc.Tests           xUnit tests: chunkers, vector math, vector store, embeddings, prompts, end-to-end pipeline
```

Design choices:

- **Dependency inversion.** Core never references a provider.
- **Strategy pattern** for chunkers.
- **Each step exposed separately** (`RetrieveAsync`, `BuildPrompt`, `GenerateStreamingAsync`) so the UI can visualise and time it.

## Roadmap

- **Level 2 (intermediate):** PDF/DOCX loaders, metadata filtering, persistent vector DB (Qdrant / pgvector / Azure AI Search),
  hybrid search (BM25 + vectors, RRF), re-ranking, conversational RAG, semantic and parent-document chunking.
- **Level 3 (advanced):** query rewriting / multi-query / HyDE, contextual compression and MMR, evaluation
  (faithfulness, recall@K), semantic caching, guardrails, agentic RAG with tools, GraphRAG, OpenTelemetry.
