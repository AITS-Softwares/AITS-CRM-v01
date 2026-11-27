using Erp_Aits.Models;
using Microsoft.Data.SqlClient;
using System.Data;

namespace Erp_Aits.Services
{
    public static class TaskDelegationSchema
    {
        public static void Ensure(SqlConnection connection)
        {
            if (connection.State != ConnectionState.Open) connection.Open();
            const string sql = @"
                IF COL_LENGTH('Tasks', 'CompanyId') IS NULL
                    ALTER TABLE Tasks ADD CompanyId INT NULL;

                IF OBJECT_ID('TaskDelegations', 'U') IS NULL
                BEGIN
                    CREATE TABLE TaskDelegations (
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        TaskId INT NOT NULL,
                        FromUserId INT NULL,
                        FromName NVARCHAR(200) NOT NULL,
                        ToUserId INT NOT NULL,
                        Remark NVARCHAR(1000) NULL,
                        SequenceNumber INT NOT NULL,
                        DelegatedDate DATETIME2 NOT NULL DEFAULT GETDATE(),
                        ActionType NVARCHAR(30) NOT NULL DEFAULT 'Assigned'
                    );
                    CREATE INDEX IX_TaskDelegations_TaskId ON TaskDelegations(TaskId, SequenceNumber);
                END;

                IF OBJECT_ID('TaskAssignmentCorrections', 'U') IS NULL
                BEGIN
                    CREATE TABLE TaskAssignmentCorrections (
                        Id INT IDENTITY(1,1) PRIMARY KEY,
                        TaskId INT NOT NULL,
                        OldAssigneeId INT NOT NULL,
                        NewAssigneeId INT NOT NULL,
                        CorrectedByUserId INT NULL,
                        CorrectedByName NVARCHAR(200) NOT NULL,
                        Reason NVARCHAR(500) NULL,
                        CorrectedDate DATETIME2 NOT NULL DEFAULT GETDATE()
                    );
                    CREATE INDEX IX_TaskAssignmentCorrections_TaskId
                        ON TaskAssignmentCorrections(TaskId, CorrectedDate);
                END";
            using var command = new SqlCommand(sql, connection);
            command.ExecuteNonQuery();
        }

        public static void AddInitial(SqlConnection connection, int taskId, int? fromUserId, string fromName, int toUserId)
        {
            Ensure(connection);
            const string sql = @"IF NOT EXISTS (SELECT 1 FROM TaskDelegations WHERE TaskId=@TaskId)
                INSERT INTO TaskDelegations(TaskId,FromUserId,FromName,ToUserId,Remark,SequenceNumber,ActionType)
                VALUES(@TaskId,@FromUserId,@FromName,@ToUserId,NULL,1,'Assigned')";
            using var command = new SqlCommand(sql, connection);
            command.Parameters.AddWithValue("@TaskId", taskId);
            command.Parameters.AddWithValue("@FromUserId", fromUserId ?? (object)DBNull.Value);
            command.Parameters.AddWithValue("@FromName", string.IsNullOrWhiteSpace(fromName) ? "System" : fromName);
            command.Parameters.AddWithValue("@ToUserId", toUserId);
            command.ExecuteNonQuery();
        }

        public static List<TaskDelegationStep> GetChain(SqlConnection connection, int taskId, string? fallbackCreator = null, string? fallbackAssignee = null)
        {
            Ensure(connection);
            var result = new List<TaskDelegationStep>();
            const string sql = @"SELECT d.Id,d.TaskId,d.FromUserId,d.FromName,d.ToUserId,
                    COALESCE(u.Name,'Unknown User') ToName,d.Remark,d.SequenceNumber,d.DelegatedDate,d.ActionType
                FROM TaskDelegations d LEFT JOIN Users u ON d.ToUserId=u.Id
                WHERE d.TaskId=@TaskId ORDER BY d.SequenceNumber,d.Id";
            using var command = new SqlCommand(sql, connection);
            command.Parameters.AddWithValue("@TaskId", taskId);
            using var reader = command.ExecuteReader();
            while (reader.Read()) result.Add(new TaskDelegationStep {
                Id=Convert.ToInt32(reader["Id"]), TaskId=taskId,
                FromUserId=reader["FromUserId"]==DBNull.Value?null:Convert.ToInt32(reader["FromUserId"]),
                FromName=reader["FromName"]?.ToString()??"System", ToUserId=Convert.ToInt32(reader["ToUserId"]),
                ToName=reader["ToName"]?.ToString()??"Unknown User", Remark=reader["Remark"]?.ToString(),
                SequenceNumber=Convert.ToInt32(reader["SequenceNumber"]), DelegatedDate=Convert.ToDateTime(reader["DelegatedDate"]),
                ActionType=reader["ActionType"]?.ToString()??"Assigned"
            });
            if (result.Count==0 && (!string.IsNullOrWhiteSpace(fallbackCreator)||!string.IsNullOrWhiteSpace(fallbackAssignee)))
                result.Add(new TaskDelegationStep { TaskId=taskId, FromName=fallbackCreator??"System", ToName=fallbackAssignee??"Unassigned", SequenceNumber=1, ActionType="Assigned" });
            return result;
        }
    }
}
