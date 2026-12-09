CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    migration_id character varying(150) NOT NULL,
    product_version character varying(32) NOT NULL,
    CONSTRAINT pk___ef_migrations_history PRIMARY KEY (migration_id)
);

START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE SEQUENCE import_job_number_seq START WITH 1 INCREMENT BY 1 NO CYCLE;
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE TABLE users (
        id uuid NOT NULL,
        user_name character varying(64) NOT NULL,
        password_hash text NOT NULL,
        role character varying(20) NOT NULL,
        created_at timestamp with time zone NOT NULL,
        CONSTRAINT pk_users PRIMARY KEY (id),
        CONSTRAINT ck_users_role CHECK (role IN ('Admin','Operator'))
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE TABLE import_jobs (
        id uuid NOT NULL,
        job_number character varying(24) NOT NULL,
        original_file_name character varying(255) NOT NULL,
        stored_file_name character varying(64) NOT NULL,
        file_size_bytes bigint NOT NULL,
        content_sha256 character(64) NOT NULL,
        status character varying(20) NOT NULL,
        total_rows integer,
        processed_rows integer NOT NULL DEFAULT 0,
        success_rows integer NOT NULL DEFAULT 0,
        failed_rows integer NOT NULL DEFAULT 0,
        duplicate_rows integer NOT NULL DEFAULT 0,
        last_committed_row integer NOT NULL DEFAULT 1,
        failure_code character varying(40),
        failure_reason text,
        attempt_count integer NOT NULL DEFAULT 0,
        locked_by character varying(100),
        lease_expires_at timestamp with time zone,
        uploaded_by uuid NOT NULL,
        uploaded_at timestamp with time zone NOT NULL,
        started_at timestamp with time zone,
        completed_at timestamp with time zone,
        CONSTRAINT pk_import_jobs PRIMARY KEY (id),
        CONSTRAINT ck_import_jobs_counters CHECK (processed_rows = success_rows + failed_rows + duplicate_rows),
        CONSTRAINT ck_import_jobs_status CHECK (status IN ('Pending','Processing','Completed','PartiallyCompleted','Failed')),
        CONSTRAINT fk_import_jobs_users_uploaded_by FOREIGN KEY (uploaded_by) REFERENCES users (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE TABLE customers (
        id bigint GENERATED ALWAYS AS IDENTITY,
        customer_no character varying(50) NOT NULL,
        national_id character(11) NOT NULL,
        first_name character varying(100) NOT NULL,
        last_name character varying(100) NOT NULL,
        email character varying(254) NOT NULL,
        phone character varying(20) NOT NULL,
        birth_date date NOT NULL,
        registered_at timestamp with time zone NOT NULL,
        import_job_id uuid NOT NULL,
        source_row_number integer NOT NULL,
        imported_at timestamp with time zone NOT NULL DEFAULT (now()),
        CONSTRAINT pk_customers PRIMARY KEY (id),
        CONSTRAINT fk_customers_import_jobs_import_job_id FOREIGN KEY (import_job_id) REFERENCES import_jobs (id)
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE TABLE import_row_errors (
        id bigint GENERATED ALWAYS AS IDENTITY,
        job_id uuid NOT NULL,
        row_number integer NOT NULL,
        error_type character varying(12) NOT NULL,
        error_codes text[] NOT NULL,
        error_message text NOT NULL,
        raw_data text NOT NULL,
        CONSTRAINT pk_import_row_errors PRIMARY KEY (id),
        CONSTRAINT ck_import_row_errors_error_type CHECK (error_type IN ('Validation','Duplicate')),
        CONSTRAINT fk_import_row_errors_import_jobs_job_id FOREIGN KEY (job_id) REFERENCES import_jobs (id) ON DELETE CASCADE
    );
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE UNIQUE INDEX ux_customers_customer_no ON customers (customer_no);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE UNIQUE INDEX ux_customers_national_id ON customers (national_id);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE INDEX ix_import_jobs_owner ON import_jobs (uploaded_by, uploaded_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE INDEX ix_import_jobs_queue ON import_jobs (uploaded_at) WHERE status IN ('Pending','Processing');
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE INDEX ix_import_jobs_uploaded ON import_jobs (uploaded_at DESC);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE UNIQUE INDEX ux_import_jobs_job_number ON import_jobs (job_number);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE UNIQUE INDEX ux_import_row_errors_job_row ON import_row_errors (job_id, row_number);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    CREATE UNIQUE INDEX ux_users_user_name ON users (user_name);
    END IF;
END $EF$;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "migration_id" = '20261130113905_InitialSchema') THEN
    INSERT INTO "__EFMigrationsHistory" (migration_id, product_version)
    VALUES ('20261130113905_InitialSchema', '10.0.15');
    END IF;
END $EF$;
COMMIT;

