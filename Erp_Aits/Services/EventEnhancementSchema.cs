using Microsoft.Data.SqlClient;
using System.Data;

namespace Erp_Aits.Services
{
    public static class EventEnhancementSchema
    {
        public const int MaxCoPartners = 5;

        public static void Ensure(SqlConnection connection)
        {
            if (connection.State != ConnectionState.Open)
            {
                connection.Open();
            }

            const string sql = @"
                IF COL_LENGTH('Events', 'CompanyId') IS NULL ALTER TABLE Events ADD CompanyId INT NULL;
                IF COL_LENGTH('Events', 'CoPartner1') IS NULL ALTER TABLE Events ADD CoPartner1 NVARCHAR(200) NULL;
                IF COL_LENGTH('Events', 'CoPartner2') IS NULL ALTER TABLE Events ADD CoPartner2 NVARCHAR(200) NULL;
                IF COL_LENGTH('Events', 'CoPartner3') IS NULL ALTER TABLE Events ADD CoPartner3 NVARCHAR(200) NULL;
                IF COL_LENGTH('Events', 'CoPartner4') IS NULL ALTER TABLE Events ADD CoPartner4 NVARCHAR(200) NULL;
                IF COL_LENGTH('Events', 'CoPartner5') IS NULL ALTER TABLE Events ADD CoPartner5 NVARCHAR(200) NULL;
                IF COL_LENGTH('Events', 'CheckInTime') IS NULL ALTER TABLE Events ADD CheckInTime DATETIME2 NULL;
                IF COL_LENGTH('Events', 'CheckOutTime') IS NULL ALTER TABLE Events ADD CheckOutTime DATETIME2 NULL;
                IF COL_LENGTH('Events', 'CheckOutRemark') IS NULL ALTER TABLE Events ADD CheckOutRemark NVARCHAR(1000) NULL;
                IF COL_LENGTH('Events', 'CheckInLatitude') IS NULL ALTER TABLE Events ADD CheckInLatitude DECIMAL(10,7) NULL;
                IF COL_LENGTH('Events', 'CheckInLongitude') IS NULL ALTER TABLE Events ADD CheckInLongitude DECIMAL(10,7) NULL;";

            using var command = new SqlCommand(sql, connection);
            command.ExecuteNonQuery();
        }

        public static List<string> NormalizeCoPartners(IEnumerable<string>? names)
        {
            return (names ?? Enumerable.Empty<string>())
                .Select(name => name?.Trim())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Take(MaxCoPartners)
                .Cast<string>()
                .ToList();
        }

        public static void AddCoPartnerParameters(SqlCommand command, IEnumerable<string>? names)
        {
            var normalized = NormalizeCoPartners(names);
            for (var index = 0; index < MaxCoPartners; index++)
            {
                command.Parameters.AddWithValue($"@CoPartner{index + 1}",
                    index < normalized.Count ? normalized[index] : DBNull.Value);
            }
        }
    }
}
