-- Runs once, on first container start (empty data volume).
-- To re-run after editing: docker compose down -v, then docker compose up -d

-- Enable pgvector: adds the vector type, distance operators (<=>, <->, <#>) and the HNSW/IVFFlat index methods.
CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE IF NOT EXISTS chunks (
    id            bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,  -- auto-increment id (modern replacement for serial)
    document_name text NOT NULL,                                    -- source file, e.g. 'fees-policy.md'
    section       text,                                             -- heading the chunk came from (nullable)
    content       text NOT NULL,                                    -- chunk text that gets sent to the LLM
    embedding     vector(1024) NOT NULL                             -- must match bge-m3's 1024 dimensions
);

-- HNSW approximate-nearest-neighbour index for cosine distance.
-- vector_cosine_ops serves the <=> operator: ORDER BY embedding <=> @query LIMIT k
CREATE INDEX IF NOT EXISTS chunks_embedding_hnsw_idx
    ON chunks USING hnsw (embedding vector_cosine_ops);
