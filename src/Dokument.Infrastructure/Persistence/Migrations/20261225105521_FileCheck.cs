using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Dokument.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class FileCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "integrity_checks",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    trigger = table.Column<string>(type: "text", nullable: false),
                    requested_by = table.Column<Guid>(type: "uuid", nullable: true),
                    scheduled_for = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    status = table.Column<string>(type: "text", nullable: false),
                    queued_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false
                    ),
                    started_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    finished_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    locked_until = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    stop_requested = table.Column<bool>(type: "boolean", nullable: false),
                    files_total = table.Column<int>(type: "integer", nullable: false),
                    files_checked = table.Column<int>(type: "integer", nullable: false),
                    bytes_total = table.Column<long>(type: "bigint", nullable: false),
                    bytes_checked = table.Column<long>(type: "bigint", nullable: false),
                    missing = table.Column<int>(type: "integer", nullable: false),
                    changed = table.Column<int>(type: "integer", nullable: false),
                    extra_files = table.Column<int>(type: "integer", nullable: false),
                    extra_bytes = table.Column<long>(type: "bigint", nullable: false),
                    counts_fixed = table.Column<int>(type: "integer", nullable: false),
                    extra_removed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    extra_removed_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                    error = table.Column<string>(type: "text", nullable: true),
                    dismissed = table.Column<bool>(type: "boolean", nullable: false),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_integrity_checks", x => x.id);
                    table.ForeignKey(
                        name: "FK_integrity_checks_users_extra_removed_by",
                        column: x => x.extra_removed_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull
                    );
                    table.ForeignKey(
                        name: "FK_integrity_checks_users_requested_by",
                        column: x => x.requested_by,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull
                    );
                }
            );

            migrationBuilder.CreateTable(
                name: "integrity_problems",
                columns: table => new
                {
                    id = table
                        .Column<long>(type: "bigint", nullable: false)
                        .Annotation(
                            "Npgsql:ValueGenerationStrategy",
                            NpgsqlValueGenerationStrategy.IdentityAlwaysColumn
                        ),
                    check_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: true),
                    hash = table.Column<byte[]>(type: "bytea", nullable: true),
                    path = table.Column<string>(type: "text", nullable: false),
                    size = table.Column<long>(type: "bigint", nullable: false),
                    actual_size = table.Column<long>(type: "bigint", nullable: true),
                    modified_at = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: true
                    ),
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_integrity_problems", x => x.id);
                    table.ForeignKey(
                        name: "FK_integrity_problems_integrity_checks_check_id",
                        column: x => x.check_id,
                        principalTable: "integrity_checks",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade
                    );
                }
            );

            migrationBuilder.CreateIndex(
                name: "IX_integrity_checks_extra_removed_by",
                table: "integrity_checks",
                column: "extra_removed_by"
            );

            migrationBuilder.CreateIndex(
                name: "IX_integrity_checks_queued_at",
                table: "integrity_checks",
                column: "queued_at"
            );

            migrationBuilder.CreateIndex(
                name: "IX_integrity_checks_requested_by",
                table: "integrity_checks",
                column: "requested_by"
            );

            migrationBuilder.CreateIndex(
                name: "IX_integrity_checks_scheduled_for",
                table: "integrity_checks",
                column: "scheduled_for",
                unique: true
            );

            migrationBuilder.CreateIndex(
                name: "IX_integrity_problems_check_id_kind",
                table: "integrity_problems",
                columns: new[] { "check_id", "kind" }
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(name: "integrity_problems");

            migrationBuilder.DropTable(name: "integrity_checks");
        }
    }
}
