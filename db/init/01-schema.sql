-- Runs once on first container start (empty data volume).
-- To re-run after editing: docker compose down -v, then docker compose up -d

-- Enable pgvector (adds the "vector" type, distance operators and index methods).
CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE IF NOT EXISTS chunks (
    id        bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,  -- modern replacement for serial
    content   text NOT NULL,                                    -- the chunk text sent to the LLM
    source    text NOT NULL,                                    -- e.g. file name or URL it came from
    section   text,                                             -- optional heading inside the source
    embedding vector(1024) NOT NULL                             -- must match bge-m3's 1024 dimensions
);

-- HNSW approximate-nearest-neighbour index for cosine distance.
-- vector_cosine_ops pairs with the <=> operator: ORDER BY embedding <=> @query LIMIT k
CREATE INDEX IF NOT EXISTS chunks_embedding_hnsw_idx
    ON chunks USING hnsw (embedding vector_cosine_ops);
