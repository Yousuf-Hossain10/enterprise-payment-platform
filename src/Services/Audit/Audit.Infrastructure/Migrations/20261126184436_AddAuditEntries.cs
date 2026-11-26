using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Audit.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAuditEntries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AuditEntries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    EventMessageId = table.Column<Guid>(type: "uuid", nullable: false),
                    EventType = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EntityId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Payload = table.Column<string>(type: "text", nullable: false),
                    CorrelationId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecordedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PreviousHash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    Hash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AuditEntries", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_CorrelationId",
                table: "AuditEntries",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_EntityId_OccurredAtUtc",
                table: "AuditEntries",
                columns: new[] { "EntityId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_EventMessageId",
                table: "AuditEntries",
                column: "EventMessageId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_EventType_OccurredAtUtc",
                table: "AuditEntries",
                columns: new[] { "EventType", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AuditEntries_Sequence",
                table: "AuditEntries",
                column: "Sequence",
                unique: true);

            // ---- Append-only enforcement, in the database itself (not application convention) ----
            //
            // Layer 1 - privileges. The running service connects as the `audit_writer` role, which is
            // granted SELECT and INSERT only: UPDATE, DELETE and TRUNCATE fail with "permission denied".
            // A table owner can always re-grant itself anything, so this layer only constrains a role
            // that is NOT the owner - which is exactly why the service must not run as the owner.
            // The role is created by infra/postgres-init (cluster-level, with its password kept out of
            // migrations); the grant is skipped when the role does not exist so migrations still apply
            // on a bare database.
            migrationBuilder.Sql(@"REVOKE ALL ON TABLE ""AuditEntries"" FROM PUBLIC;");
            migrationBuilder.Sql(@"
DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'audit_writer') THEN
        GRANT SELECT, INSERT ON TABLE ""AuditEntries"" TO audit_writer;
    END IF;
END
$$;");

            // Layer 2 - triggers. Reject UPDATE, DELETE and TRUNCATE for EVERY role including the
            // owner and superusers, so an accidental `UPDATE`/`DELETE` from a console or a buggy
            // migration fails loudly. A privileged operator can still drop the trigger deliberately;
            // that is detectable (schema change) and is why the hash chain exists as a third layer.
            migrationBuilder.Sql(@"
CREATE FUNCTION audit_entries_reject_mutation() RETURNS trigger AS $$
BEGIN
    RAISE EXCEPTION 'AuditEntries is append-only: % is not permitted', TG_OP
        USING ERRCODE = 'restrict_violation';
END;
$$ LANGUAGE plpgsql;");
            migrationBuilder.Sql(@"
CREATE TRIGGER audit_entries_no_update_delete
    BEFORE UPDATE OR DELETE ON ""AuditEntries""
    FOR EACH ROW EXECUTE FUNCTION audit_entries_reject_mutation();");
            migrationBuilder.Sql(@"
CREATE TRIGGER audit_entries_no_truncate
    BEFORE TRUNCATE ON ""AuditEntries""
    FOR EACH STATEMENT EXECUTE FUNCTION audit_entries_reject_mutation();");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AuditEntries");

            migrationBuilder.Sql("DROP FUNCTION IF EXISTS audit_entries_reject_mutation();");
        }
    }
}
