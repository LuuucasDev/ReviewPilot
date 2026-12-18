<div align="center">

# 🤖 ReviewPilot

**An AI code reviewer for GitHub pull requests. Claude reviews the diff and ReviewPilot posts inline comments that GitHub can actually place, focused on bugs and security instead of style.**

[![CI](https://github.com/LuuucasDev/ReviewPilot/actions/workflows/ci.yml/badge.svg)](https://github.com/LuuucasDev/ReviewPilot/actions/workflows/ci.yml)
![.NET](https://img.shields.io/badge/.NET-10_LTS-512BD4?logo=dotnet)
![GitHub](https://img.shields.io/badge/GitHub-webhooks-181717?logo=github)
![Claude](https://img.shields.io/badge/AI-Claude_(Anthropic)-D97757)
![License](https://img.shields.io/badge/license-MIT-blue)

</div>

---

## How it works

```mermaid
sequenceDiagram
    participant GH as GitHub
    participant API as ReviewPilot API
    participant Q as Backlog (Channel)
    participant W as Review worker
    participant C as Claude

    GH->>API: POST /webhooks/github (pull_request opened/synchronize)
    API->>API: verify HMAC-SHA256 signature (constant time)
    API->>Q: enqueue (deduplicated by repo#PR@commit)
    API-->>GH: 202 Accepted (well within GitHub's 10 s timeout)
    W->>GH: GET pull request diff
    W->>W: parse diff · skip lock/generated/binary/huge files
    W->>C: changed files with [L123] line markers
    C-->>W: typed review (summary + comments)
    W->>W: keep only comments on lines that exist in the diff, dedupe, cap per file
    W->>GH: POST review (event = COMMENT, inline comments + suggestions)
```

### What makes the comments trustworthy

| Problem with naive AI reviewers | ReviewPilot |
|---|---|
| Comments on lines that don't exist (GitHub rejects the whole review) | A **diff parser** maps every added/context line to its new-file line number, and comments outside the diff are **discarded** |
| Noise about formatting and praise | The prompt focuses on bugs, security, concurrency and error handling, with **max 3 comments per file** and **20 per review**, sorted by severity |
| Reviewing `package-lock.json` and generated code | **File filter**: lock files, minified, generated, vendored, binary and >800-line files are skipped and listed in the summary |
| Webhook retries cause duplicate reviews | **Idempotent backlog** keyed by `repo#PR@headSha` |
| Forged webhook calls | **HMAC-SHA256 signature** verified with `CryptographicOperations.FixedTimeEquals` |
| Bot blocks merges | Reviews are posted as **COMMENT**: humans own approve/request-changes |
| Prompt injection inside the code | The diff is treated as data, and the model is told to ignore instructions found in it |

Example of a comment as it appears on GitHub (Claude reviewer):

> 🔴 **critical** · security
>
> SQL built with string concatenation/interpolation is vulnerable to injection. Use parameters.
> ```suggestion
> var order = _db.QueryFirst<Order>("SELECT * FROM orders WHERE id = @id", new { id });
> ```

## 🚀 Setup

1. **Run it**

   ```bash
   git clone https://github.com/LuuucasDev/ReviewPilot.git && cd ReviewPilot
   ANTHROPIC_API_KEY=sk-ant-... GITHUB_TOKEN=ghp_... GITHUB_WEBHOOK_SECRET=change-me docker compose up --build
   ```

2. **Add a webhook** to your repository (*Settings → Webhooks*):
   - Payload URL: `https://<your-host>/webhooks/github` (for local tests, use a tunnel such as ngrok)
   - Content type: `application/json`, Secret: the same `GITHUB_WEBHOOK_SECRET`
   - Events: **Pull requests**

3. The token needs *Pull requests: read & write* on the repository (a fine-grained PAT, or a GitHub App installation token).

### Try it without GitHub

```bash
git diff main | jq -Rs '{diff: .}' | curl -s -X POST localhost:8080/api/v1/reviews -H 'Content-Type: application/json' -d @-
```

Without an Anthropic key, a **heuristic reviewer** runs instead. It catches hard-coded secrets, `.Result`/`.Wait()`, empty `catch`, `async void`, SQL concatenation, `Console.WriteLine` and new TODOs. Try it on [`samples/pr.diff`](samples/pr.diff).

## 📡 API

| Method | Route | Description |
|---|---|---|
| `POST` | `/webhooks/github` | GitHub webhook (`pull_request`): signature check → queue → `202` |
| `POST` | `/api/v1/reviews` | Review a raw unified diff and return the comments |
| `GET` | `/api/v1/reviews/recent` | Last reviews processed from webhooks |

## 🧪 Tests

`dotnet test`: 8 tests.

- **Diff parsing:** new-file line mapping for added and context lines, plus file filtering.
- **Heuristic reviewer:** finds the planted issues in the sample PR.
- **Comment validation:** hallucinated lines, unknown files and duplicates are discarded, and severities are normalised.
- **Webhook flow** with a fake GitHub client: invalid signatures are rejected, a PR gets exactly one review per commit even if GitHub redelivers, and drafts and closed events are ignored.
- **Comment rendering:** GitHub suggestion formatting.

## 🛠️ Tech stack

**.NET 10 (LTS)** · ASP.NET Core Minimal APIs · `System.Threading.Channels` + BackgroundService · typed `HttpClient` for the GitHub REST API · **Anthropic C# SDK** + **Microsoft.Extensions.AI** (structured output) · HMAC webhook verification · xUnit v3 · Docker · GitHub Actions

## 🗺️ Roadmap

- [ ] GitHub App authentication (JWT → installation tokens) for multi-repo installs
- [ ] Repository-level config (`.reviewpilot.yml`): rules, paths, severity threshold
- [ ] Incremental reviews on `synchronize` (only the new commits)
- [ ] Durable queue (Azure Service Bus / RabbitMQ) for horizontal scaling

## 📄 License

MIT. See [LICENSE](LICENSE).

---

<div align="center">
Built by <a href="https://github.com/LuuucasDev">Lucas Alves</a> · Back-end engineer (C#/.NET, Python)
</div>
