using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Dokument.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Partitions the audit log by month on <c>at</c> (docs/design.md §18), keeping its rows: a partition per month
    /// that has events, this month and the next two, and a default partition for anything else. The server makes
    /// later months as time goes on (<c>AuditPartitions</c>).
    /// </summary>
    public partial class AuditPartitions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                ALTER TABLE audit_events RENAME TO audit_events_old;
                ALTER INDEX "PK_audit_events" RENAME TO "PK_audit_events_old";
                ALTER INDEX "IX_audit_events_at" RENAME TO "IX_audit_events_old_at";
                ALTER INDEX "IX_audit_events_target_node_id_at" RENAME TO "IX_audit_events_old_target_node_id_at";

                CREATE TABLE audit_events (LIKE audit_events_old INCLUDING DEFAULTS) PARTITION BY RANGE (at);
                ALTER TABLE audit_events ADD CONSTRAINT "PK_audit_events" PRIMARY KEY (id, at);
                CREATE INDEX "IX_audit_events_at" ON audit_events (at);
                CREATE INDEX "IX_audit_events_target_node_id_at" ON audit_events (target_node_id, at);
                CREATE TABLE audit_events_default PARTITION OF audit_events DEFAULT;

                DO $$
                DECLARE m timestamp;
                BEGIN
                    FOR m IN
                        SELECT date_trunc('month', at AT TIME ZONE 'UTC') FROM audit_events_old
                        UNION SELECT date_trunc('month', now() AT TIME ZONE 'UTC') + make_interval(months => n)
                        FROM generate_series(0, 2) n
                    LOOP
                        EXECUTE format(
                            'CREATE TABLE %I PARTITION OF audit_events FOR VALUES FROM (%L) TO (%L)',
                            'audit_events_' || to_char(m, 'YYYY_MM'),
                            to_char(m, 'YYYY-MM-DD') || ' 00:00:00+00',
                            to_char(m + interval '1 month', 'YYYY-MM-DD') || ' 00:00:00+00');
                    END LOOP;
                END $$;

                INSERT INTO audit_events SELECT * FROM audit_events_old;
                DROP TABLE audit_events_old;
                """
            );
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE TABLE audit_events_plain (LIKE audit_events INCLUDING DEFAULTS);
                INSERT INTO audit_events_plain SELECT * FROM audit_events;
                DROP TABLE audit_events;
                ALTER TABLE audit_events_plain RENAME TO audit_events;
                ALTER TABLE audit_events ADD CONSTRAINT "PK_audit_events" PRIMARY KEY (id);
                CREATE INDEX "IX_audit_events_at" ON audit_events (at);
                CREATE INDEX "IX_audit_events_target_node_id_at" ON audit_events (target_node_id, at);
                """
            );
        }
    }
}
