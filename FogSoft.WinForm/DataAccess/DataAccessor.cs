using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml;
using FogSoft.WinForm.Classes;
using Microsoft.ApplicationBlocks.Data;
using Microsoft.Extensions.Caching.Memory;

namespace FogSoft.WinForm.DataAccess
{
	/// <summary>
	/// Data Accessor Layer class
	/// </summary>
	public static class DataAccessor
	{
		#region Internal Class --------------------------------

		private class ProcedureConfig
		{
			public readonly string ProcedureName;
			public readonly string ProcedureType;
			public readonly int ConnectionTimeout;
			public readonly bool IsTransactionRequired;
			public readonly int CachingTime;
			private readonly string[] tableAliases;

			public ProcedureConfig(DataRow row, ICollection<DataRow> tableAliaseRows)
			{
				ProcedureType = row["procedureType"].ToString();
				ProcedureName = row["name"].ToString();
				ConnectionTimeout = ParseHelper.ParseToInt32(row["connectionTimeout"].ToString());
				IsTransactionRequired = ParseHelper.ParseToBoolean(row["isTransactionRequired"].ToString());
				CachingTime = ParseHelper.ParseToInt32(row["cachingTime"].ToString());

                if (tableAliaseRows.Count == 0)
				{
					tableAliases = new string[1];
					tableAliases[0] = Constants.TableNames.Data;
				}
				else
				{
					tableAliases = new string[tableAliaseRows.Count];
					int i = 0;
					foreach (DataRow aliasRow in tableAliaseRows)
					{
						tableAliases[i++] = aliasRow["name"].ToString();
					}
				}
			}

			public void ProcessDataSet(DataSet ds)
			{
				for (int i = 0; i < ds.Tables.Count; i++)
				{
					ds.Tables[i].TableName = tableAliases.Length > i ? tableAliases[i] : i.ToString();
				}
			}
		}

		#endregion

		public const int DEFAULT_TIMEOUT = 30;
		private struct ParamNames
		{
			public const string LoggedUserID = "loggedUserId";
			public const string LanguageCode = "languageCode";
        }


		/// <summary>
		/// Main Connection String
		/// </summary>
		public static string ConnectionString
		{
			get
			{
				return ConfigurationUtil.ConnectionStringMain.ConnectionString;
			}
		}

		private static readonly Dictionary<string, ProcedureConfig> procedureConfigs = new Dictionary<string, ProcedureConfig>();
        private static readonly Dictionary<string, ProcedureConfig> procedureConfigsByName = new Dictionary<string, ProcedureConfig>();
        private static readonly IMemoryCache _cache = new MemoryCache(new MemoryCacheOptions());

        // Ключи из iMessage, которые показываются пользователю, но означают реальный
        // сбой, а не отказ по бизнес-правилу, — их запись остаётся уровнем ERROR
        // (со стеком и execScript). См. docs/LOGGING.md.
        private static readonly HashSet<string> _businessMessagesKeptAsError =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "InternalError", "TransactionError" };
        // Транзакция живёт между отдельными вызовами: BeginTransaction ... DoAction ...
        // CommitTransaction. Она должна следовать за логическим потоком выполнения,
        // а не за потоком ОС: в вебе между этими вызовами возможен await и переход на
        // другой поток пула, при котором [ThreadStatic] потерял бы транзакцию.
        // Свойство намеренно оставлено с прежним именем, чтобы не менять места использования.
        // См. docs/tasks/web-migration.md, этап 0.
        private static readonly AsyncLocal<SqlTransaction> _transactionSlot = new AsyncLocal<SqlTransaction>();

        /// <summary>
        /// Проверка права на действие. Подставляется при старте тем же приёмом, что
        /// и <see cref="SecurityManager.ILoggedUserStorage"/>: десктоп ничего не
        /// подставляет и работает как раньше, веб подставляет свою.
        ///
        /// Почему проверка стоит именно здесь. <see cref="DoAction"/> — единственное
        /// место, через которое проходят ВСЕ операции по метаданным: и чтение
        /// (<c>ObjectsIterator.GetContent</c>), и сохранение
        /// (<c>PresentationObject.Update</c>), и удаление
        /// (<c>PresentationObject.Delete</c>). В десктопе права только гасят кнопки
        /// в интерфейсе (<c>IsActionEnabled</c> зовут формы и гриды), то есть защиты
        /// на исполнении нет вообще; в вебе адрес вызывается напрямую, минуя меню и
        /// тулбар. См. docs/tasks/web-migration.md, раздел 7 п.1.
        /// </summary>
        public interface IActionAuthorization
        {
            /// <summary>
            /// Бросает исключение, если пользователю нельзя выполнять это действие.
            /// Молчит, если можно.
            /// </summary>
            void EnsureAllowed(int entityId, string actionName, int interfaceObjectId);
        }

        private sealed class AllowAllAuthorization : IActionAuthorization
        {
            public void EnsureAllowed(int entityId, string actionName, int interfaceObjectId)
            {
            }
        }

        private static IActionAuthorization _authorization = new AllowAllAuthorization();

        public static void SetActionAuthorization(IActionAuthorization authorization)
        {
            _authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
        }

        /// <summary>
        /// Язык интерфейса для процедур с параметром <c>@languageCode</c>, которым вызывающий
        /// его не передал (docs/tasks/web-i18n.md, этап 6). Десктоп не задаёт — процедура
        /// берёт своё умолчание 'ru'; веб подставляет язык пользователя.
        /// </summary>
        private static Func<string> _languageCodeProvider;

        public static void SetLanguageCodeProvider(Func<string> provider)
        {
            _languageCodeProvider = provider;
        }

        private static SqlTransaction _transaction
        {
            get { return _transactionSlot.Value; }
            set { _transactionSlot.Value = value; }
        }

        // В отличие от транзакции, это не состояние потока выполнения, а временный буфер
        // внутри одного вызова: присваивается и читается в пределах одного синхронного
        // метода, awaitов между этим нет. Поэтому [ThreadStatic] здесь корректен и дешевле
        // AsyncLocal (путь горячий — через него идёт каждый вызов процедуры).
        // Условие остаётся верным, пока методы DataAccessor синхронные.
        [ThreadStatic] private static SqlParameter[] _commandParameters;

        public static void ClearHash()
		{
			procedureConfigs.Clear();
            procedureConfigsByName.Clear();
            SqlHelperParameterCache.ClearParamCache();
		}

		public static void LoadProcedureConfig()
		{
			DataSet ds = LoadDataSet("ProcedureConfigurationRetrieve", null);
			// коллекция процедур с доступом по ключу
			foreach (DataRow row in ds.Tables[0].Rows)
			{
				string key =
					string.Format("{0}_{1}_{2}", row[Constants.ParamNames.EntityId],
					              row[Constants.ParamNames.ActionName],
					              row[Constants.ParamNames.ModuleId]);
				string storedProcedureId = row["storedProcedureID"].ToString();
				DataRow[] selectedRows = ds.Tables[1].Select("storedProcedureID=" + storedProcedureId);
				ProcedureConfig config = new ProcedureConfig(row, selectedRows);
				procedureConfigs.Add(key, config);
            }
            // коллекция процедур с доступом по имени процедуры
            foreach (DataRow row in ds.Tables[2].Rows)
            {
                string storedProcedureId = row["storedProcedureID"].ToString();
                DataRow[] selectedRows = ds.Tables[1].Select("storedProcedureID=" + storedProcedureId);
                ProcedureConfig config = new ProcedureConfig(row, selectedRows);
                procedureConfigsByName.Add(config.ProcedureName, config);
            }
        }
		
		public static void BeginTransaction()
		{
			SqlConnection connection = new SqlConnection(ConnectionString);
			connection.Open();
			_transaction = connection.BeginTransaction();
			_transactionConnection = connection;
        }

        // Соединение транзакции открывает BeginTransaction, и закрывать его должен тот, кто
        // транзакцию завершает: без Close оно возвращалось в пул только после сборки мусора
        // (в вебе пул общий на всех пользователей). Ссылка хранится отдельно: у транзакции,
        // которую уже откатил сервер (взаимоблокировка), Connection — null.
        private static readonly AsyncLocal<SqlConnection> _transactionConnectionSlot = new AsyncLocal<SqlConnection>();

        private static SqlConnection _transactionConnection
        {
            get { return _transactionConnectionSlot.Value; }
            set { _transactionConnectionSlot.Value = value; }
        }

        public static void CommitTransaction()
        {
            // Если Commit упал, транзакция остаётся — вызывающий откатит её в catch.
            _transaction.Commit();
			_transaction = null;
			CloseTransactionConnection();
        }

        public static void RollbackTransaction()
        {
            try
            {
                _transaction.Rollback();
            }
            finally
            {
                // Rollback бросает, если сервер уже откатил транзакцию сам; без обнуления
                // следующие вызовы в этом потоке пошли бы в мёртвую транзакцию.
                _transaction = null;
                CloseTransactionConnection();
            }
        }

        /// <summary>
        /// Точка сохранения внутри транзакции BeginTransaction: часть работы можно откатить, не теряя остального
        /// (веер — отказ одного слота пачки не отменяет остальные). Откат к точке не закрывает транзакцию.
        /// </summary>
        public static void SaveTransactionPoint(string name)
        {
            _transaction.Save(name);
        }

        public static void RollbackToTransactionPoint(string name)
        {
            _transaction.Rollback(name);
        }

        private static void CloseTransactionConnection()
        {
            SqlConnection connection = _transactionConnection;
            _transactionConnection = null;
            if (connection != null)
                connection.Dispose();
        }

        public static object DoAction(Dictionary<string, object> parameters, bool forceFlag = false)
		{
			parameters[ParamNames.LoggedUserID] = SecurityManager.LoggedUser.Id;
			MessageAccessor.Parameters = parameters;

			Authorize(parameters);

			// find stored procedure by name
			string key = GetProcKey(parameters);
			ProcedureConfig config = procedureConfigs[key];
			if (config.ProcedureType == "RECORDSET")
			{
				DataSet ds = LoadDataSet(config.ProcedureName, parameters, config.ConnectionTimeout, config.IsTransactionRequired, config.CachingTime, forceFlag);
                config.ProcessDataSet(ds);
				return ds;
			}
			if (config.ProcedureType == "NO_DATA")
				ExecuteNonQuery(config, parameters);
			return null;
		}

		public static object DoAction(Dictionary<string, object> parameters, out Dictionary<string, object> outputValues)
		{
			object result = DoAction(parameters);
			outputValues = GetOutParameters();
			return result;
		}

		/// <summary>
		/// Достаёт из параметров ту же тройку, по которой <see cref="GetProcKey"/>
		/// резолвит процедуру, и отдаёт её проверке прав. Значения кладутся сюда
		/// строками (<see cref="PrepareParameters"/>), отсюда разбор.
		/// </summary>
		private static void Authorize(Dictionary<string, object> parameters)
		{
			object entityId, actionName, moduleId;
			if (!parameters.TryGetValue(Constants.ParamNames.EntityId, out entityId)
				|| !parameters.TryGetValue(Constants.ParamNames.ActionName, out actionName)
				|| !parameters.TryGetValue(Constants.ParamNames.ModuleId, out moduleId))
				return; // не вызов по метаданным — резолвинг процедуры и так упадёт ниже

			int entity, module;
			if (!int.TryParse(Convert.ToString(entityId), out entity)
				|| !int.TryParse(Convert.ToString(moduleId), out module))
				return;

			_authorization.EnsureAllowed(entity, Convert.ToString(actionName), module);
		}

		public static bool IsProcedureExist(Dictionary<string, object> parameters)
		{
			string key = GetProcKey(parameters);
			return procedureConfigs.ContainsKey(key);
		}

		public static XmlDocument LoadXml(string procedureName)
		{
			XmlDocument xmlDoc = new XmlDocument();
			using (SqlConnection connection = new SqlConnection(ConnectionString))
			{
				connection.Open();
				string xmlString = null;
				XmlReader xmlReader = SqlHelper.ExecuteXmlReader(connection, procedureName, DEFAULT_TIMEOUT);
				xmlReader.MoveToContent();
				while (!xmlReader.EOF)
				{
					xmlString += xmlReader.ReadOuterXml();
				}
				xmlReader.Close();
				connection.Close();
				xmlDoc.LoadXml("<root>" + xmlString + "</root>");
			}
			return xmlDoc;
		}

		public static DataSet LoadDataSet(string procedureName, Dictionary<string, object> parameters)
		{
			return LoadDataSet(procedureName, parameters, DEFAULT_TIMEOUT, false);
		}

		public static DataSet LoadDataSet(string procedureName, Dictionary<string, object> parameters, int timeout)
		{
			return LoadDataSet(procedureName, parameters, timeout, false);
		}

		public static object ExecuteScalar(string procedureName, Dictionary<string, object> parameters)
		{
			return ExecuteScalar(procedureName, parameters, false);
		}

		public static object ExecuteScalar(string procedureName, Dictionary<string, object> parameters, bool isTransactionRequired)
		{
			try
			{
                object res = null;
                parameters[ParamNames.LoggedUserID] = SecurityManager.LoggedUser.Id;
                using (SqlConnection connection = new SqlConnection(ConnectionString))
				{
					using (var scope = DbExecutionScope.Start(procedureName, DEFAULT_TIMEOUT, cached: false))
					{
						connection.Open();
						_commandParameters = AssignSqlParameters(connection, procedureName, parameters);
						scope.SetExecScript(BuildExecScript(procedureName, _commandParameters));

						if (isTransactionRequired)
						{
							if (ConfigurationUtil.IsUseCustomTransaction)
							{
								throw new NotImplementedException("Cannot ExecuteScalar with custom Transactions");
							}
							else
							{
								SqlTransaction transaction = connection.BeginTransaction();
								try
								{

									res = SqlHelper.ExecuteScalar(transaction, CommandType.StoredProcedure, procedureName, DEFAULT_TIMEOUT, _commandParameters);
									transaction.Commit();

								}
								catch
								{
									transaction.Rollback();
									throw;
								}
							}
						}
						else
						{
							res = SqlHelper.ExecuteScalar(connection, CommandType.StoredProcedure, procedureName, DEFAULT_TIMEOUT, _commandParameters);
						}
						connection.Close();
					}
                    return res;
				}
			}
			catch (Exception exp)
			{
				MessageAccessor.RememberFailedCall(exp, parameters);
				if (parameters != null && exp.Data != null)
				{
					exp.Data["Procedure"] = procedureName;
					foreach (SqlParameter parameter in _commandParameters)
						exp.Data["Parameter: " + parameter.ParameterName] = parameter.Value;
				}
				throw;
			}
		}

		public static void ExecuteNonQuery(string procedureName, Dictionary<string, object> parameters)
		{
			ExecuteNonQuery(procedureName, parameters, DEFAULT_TIMEOUT, true);
		}

		private static string GetProcKey(IDictionary<string, object> parameters)
		{
			return string.Format("{0}_{1}_{2}",
			                     parameters[Constants.ParamNames.EntityId],
			                     parameters[Constants.ParamNames.ActionName],
			                     parameters[Constants.ParamNames.ModuleId]);
		}

		private static Dictionary<string, object> GetOutParameters()
		{
			Dictionary<string, object> retOutParameters =
				new Dictionary<string, object>(StringComparer.InvariantCultureIgnoreCase);

			for (int index = 0; index < _commandParameters.Length; index++)
			{
				if (_commandParameters[index].Direction != ParameterDirection.Input)
				{
					string paramName = _commandParameters[index].ParameterName.Substring(1);
					retOutParameters.Add(paramName, _commandParameters[index].Value);
				}
			}
			return retOutParameters;
		}

		private static DataSet LoadDataSet(
			string procedureName, IDictionary<string, object> parameters,
			int connectionTimeout, bool isTransactionRequired, int cachingTime = 0, bool forceFlag = false)
		{
			try
			{
				if (parameters != null && SecurityManager.LoggedUser != null)
					parameters[ParamNames.LoggedUserID] = SecurityManager.LoggedUser.Id;
				DataSet ds;

				if (_transaction != null)
				{
					using (var scope = DbExecutionScope.Start(procedureName, connectionTimeout, cached: false))
					{
						_commandParameters = AssignSqlParameters(_transaction.Connection, procedureName, parameters);
						scope.SetExecScript(BuildExecScript(procedureName, _commandParameters));
						ds = SqlHelper.ExecuteDataset(_transaction, CommandType.StoredProcedure, procedureName, connectionTimeout, _commandParameters);
						scope.SetRows(ds.Tables.Count > 0 ? ds.Tables[0].Rows.Count : 0);
					}
				}
				else
				{
					using (SqlConnection connection = new SqlConnection(ConnectionString))
					{
						using (var scope = DbExecutionScope.Start(procedureName, connectionTimeout, cached: false))
						{
							connection.Open();
							_commandParameters = AssignSqlParameters(connection, procedureName, parameters);
							scope.SetExecScript(BuildExecScript(procedureName, _commandParameters));
							if (isTransactionRequired)
							{
								if (ConfigurationUtil.IsUseCustomTransaction)
								{
									ds = SqlHelper.ExecuteDataset(connection, CommandType.Text, CreateSQLwithTransaction(procedureName),
																  connectionTimeout, _commandParameters);
								}
								else
								{
									SqlTransaction transaction = null;
									if (_transaction == null)
										transaction = connection.BeginTransaction();
									try
									{
										ds = SqlHelper.ExecuteDataset(_transaction ?? transaction, CommandType.StoredProcedure, procedureName, connectionTimeout, _commandParameters);
										transaction?.Commit();
									}
									catch
									{
										transaction?.Rollback();
										throw;
									}
								}
							}
							else
							{
								var key = procedureName + GetKeyFromParameters(_commandParameters);
								if (!forceFlag && _cache.TryGetValue(key, out DataSet value))
									ds = value;
								else
									ds = SqlHelper.ExecuteDataset(connection, CommandType.StoredProcedure, procedureName, connectionTimeout, _commandParameters);
							}

							scope.SetRows(ds.Tables.Count > 0 ? ds.Tables[0].Rows.Count : 0);
						}
					}
				}

				procedureConfigsByName.TryGetValue(procedureName, out ProcedureConfig config);
				config?.ProcessDataSet(ds);
				TranslateTypeNames(ds);
				return ds;
			}
			catch (Exception exp)
			{
				// До IsHandledBusinessMessage: первая загрузка словаря сообщений сама идёт через LoadDataSet.
				MessageAccessor.RememberFailedCall(exp, parameters);
				string execScript = null;

				if (parameters != null && exp.Data != null)
				{
					exp.Data["Procedure"] = procedureName;
					foreach (KeyValuePair<string, object> parameter in parameters)
						exp.Data["Parameter: " + parameter.Key] = parameter.Value;
				}

				try
				{
					if (_commandParameters != null)
					{
						execScript = BuildExecScript(procedureName, _commandParameters);
						if (exp.Data != null)
							exp.Data["ExecScript"] = execScript;
					}
				}
				catch
				{
					// ignore logging preparation errors
				}

				// Логируем здесь же, как в ExecuteNonQuery: исключение из чтения может быть
				// проглочено выше и не дойти до ErrorManager.PublishError (например, загрузка
				// данных отчёта идёт внутри события Crystal Reports InitReport — движок гасит
				// исключение, и в логе остаётся только INFO-строка без rows=). См. docs/LOGGING.md.
				if (IsHandledBusinessMessage(exp))
				{
					ErrorManager.Log.Warn(
						string.Format("Отклонено бизнес-правилом. Процедура: {0} — {1}", // i18n-ok: строка лога
							procedureName, exp.Message));
				}
				else
				{
					ErrorManager.Log.Error(
						string.Format("LoadDataSet failed. Procedure: {0}{1}{2}",
							procedureName,
							Environment.NewLine,
							execScript ?? "<ExecScript unavailable>"),
						exp);
				}

				throw;
			}
		}

		private static void ExecuteNonQuery(ProcedureConfig config, Dictionary<string, object> parameters)
		{
			ExecuteNonQuery(
				config.ProcedureName, parameters, config.ConnectionTimeout, config.IsTransactionRequired);
		}

		public static void ExecuteNonQuery(string procedureName, Dictionary<string, object> parameters, int connectionTimeout, bool isTransactionRequired)
		{
			try
			{
				parameters[ParamNames.LoggedUserID] = SecurityManager.LoggedUser.Id;

                MessageAccessor.Parameters = parameters;

                if (_transaction != null)
                {
                    using (var scope = DbExecutionScope.Start(procedureName, connectionTimeout, cached: false))
                    {
                        _commandParameters = AssignSqlParameters(_transaction.Connection, procedureName, parameters);
                        scope.SetExecScript(BuildExecScript(procedureName, _commandParameters));
                        SqlHelper.ExecuteNonQuery(_transaction, CommandType.StoredProcedure, procedureName, connectionTimeout, _commandParameters);
                    }

                    foreach (KeyValuePair<string, object> kvp in GetOutParameters())
                        parameters[kvp.Key] = kvp.Value;

                    return;
                }

                using (SqlConnection connection = new SqlConnection(ConnectionString))
                {
                    using (var scope = DbExecutionScope.Start(procedureName, connectionTimeout, cached: false))
                    {
                        connection.Open();
                        _commandParameters = AssignSqlParameters(connection, procedureName, parameters);
                        scope.SetExecScript(BuildExecScript(procedureName, _commandParameters));

                        if (isTransactionRequired)
                        {
                            if (ConfigurationUtil.IsUseCustomTransaction)
                            {
                                SqlHelper.ExecuteNonQuery(connection, CommandType.Text, CreateSQLwithTransaction(procedureName),
                                                  connectionTimeout,
                                                  _commandParameters);
                            }
                            else
                            {
                                SqlTransaction transaction = null;

                                if (_transaction == null)
                                    transaction = connection.BeginTransaction();
                                try
                                {
                                    SqlHelper.ExecuteNonQuery(_transaction ?? transaction, CommandType.StoredProcedure, procedureName, connectionTimeout, _commandParameters);
                                    transaction?.Commit();
                                }
                                catch
                                {
                                    transaction?.Rollback();
                                    throw;
                                }
                            }
                        }
                        else
                        {
                            SqlHelper.ExecuteNonQuery(connection, CommandType.StoredProcedure, procedureName, connectionTimeout, _commandParameters);
                        }

                        connection.Close();
                    }
                }

                foreach (KeyValuePair<string, object> kvp in GetOutParameters())
                    parameters[kvp.Key] = kvp.Value;
            }
            catch (Exception exp)
            {
                MessageAccessor.RememberFailedCall(exp, parameters);
                string execScript = null;

                if (parameters != null && exp.Data != null)
                {
                    exp.Data["Procedure"] = procedureName;

                    if (_commandParameters != null)
                    {
                        foreach (SqlParameter parameter in _commandParameters)
                            exp.Data["Parameter: " + parameter.ParameterName] = parameter.Value;
                    }
                }

                try
                {
                    if (_commandParameters != null)
                    {
                        execScript = BuildExecScript(procedureName, _commandParameters);
                        if (exp.Data != null)
                            exp.Data["ExecScript"] = execScript;
                    }
                }
                catch
                {
                    // ignore logging preparation errors
                }

                // Отказ по бизнес-правилу (RAISERROR('Ключ', 16, 1), известный
                // MessageAccessor) — это нормальный отказ пользователю, а не сбой.
                // Пишем компактный WARN без стека и execScript, чтобы не забивать лог.
                // Настоящие ошибки (таймаут, дедлок, нарушение ограничения, InternalError
                // и т.п.) — прежний ERROR со стеком. См. docs/LOGGING.md.
                if (IsHandledBusinessMessage(exp))
                {
                    ErrorManager.Log.Warn(
                        string.Format("Отклонено бизнес-правилом. Процедура: {0} — {1}", // i18n-ok: строка лога
                            procedureName, exp.Message));
                }
                else
                {
                    // Всегда логируем вызов процедуры с параметрами при ошибке
                    ErrorManager.Log.Error(
                        string.Format("ExecuteNonQuery failed. Procedure: {0}{1}{2}",
                            procedureName,
                            Environment.NewLine,
                            execScript ?? "<ExecScript unavailable>"),
                        exp);
                }

                throw;
            }
        }

        /// <summary>
        /// True, если исключение — это отказ по бизнес-правилу: RAISERROR('Ключ', 16, 1)
        /// с известным MessageAccessor ключом, который UI показывает пользователю и не
        /// логирует (см. <see cref="Classes.ErrorManager.PublishError"/>). Ключи из
        /// <see cref="_businessMessagesKeptAsError"/> исключены — это реальные сбои.
        /// </summary>
        private static bool IsHandledBusinessMessage(Exception exp)
        {
            // Дубль кампании в акции ловит уникальный индекс, а не процедура: UI показывает
            // пользователю текст iMessage.UIX_Campaign (AddCampaigns, Д-4) — это отказ, не сбой.
            if (exp is SqlException dupEx && (dupEx.Number == 2627 || dupEx.Number == 2601)
                && string.Equals(Classes.ErrorManager.GetSqlIndexName(dupEx), "UIX_Campaign", StringComparison.OrdinalIgnoreCase))
            {
                try { return MessageAccessor.GetMessage("UIX_Campaign") != null; }
                catch { return false; }
            }

            if (!(exp is SqlException sqlEx) || sqlEx.Number != 50000 || sqlEx.Class != 16)
                return false; // не прикладной RAISERROR: таймаут (-2), дедлок (1205), FK (547) и т.п.

            if (_businessMessagesKeptAsError.Contains(sqlEx.Message))
                return false;

            try { return MessageAccessor.GetMessage(sqlEx.Message) != null; }
            catch { return false; } // не смогли проверить словарь — оставляем ERROR
        }

		private static string CreateSQLwithTransaction(string procedureName)
		{
			StringBuilder builder = new StringBuilder();
			builder.AppendFormat("begin tran {0}", Environment.NewLine);
			builder.AppendFormat("set nocount on {0}", Environment.NewLine);
			builder.Append(
				@"
if @@trancount <= 0 
begin 
	raiserror('TransactionError', 16, 1)
	return
end
if @@error != 0
begin 
	rollback tran
	return
end 
		");
			builder.AppendFormat("exec {0} {1}", procedureName, Environment.NewLine);
			for (int i = 0; i < _commandParameters.Length; i++)
			{
				builder.AppendFormat("{0} = {0} {1} {2} {3}", _commandParameters[i].ParameterName
				                     , (_commandParameters[i].Direction == ParameterDirection.Output
				                        || _commandParameters[i].Direction == ParameterDirection.InputOutput)
				                       	? "output"
				                       	: string.Empty
				                     , i == (_commandParameters.Length - 1) ? string.Empty : ",", Environment.NewLine);
			}
			builder.Append(
				@"
	if @@trancount > 0 
	begin 
		if @@error = 0 commit tran else 	rollback tran
	end 
	else 
		raiserror('TransactionError', 16, 1)");
			return builder.ToString();
		}

		/// <summary>
		/// Load DataSet, execute in transaction with copy table by bulk copy
		/// </summary>
		/// <param name="procedureName"></param>
		/// <param name="parameters"></param>
		/// <param name="table"></param>
		/// <returns></returns>
		public static DataSet LoadDataSet(
			string procedureName, Dictionary<string, object> parameters, DataTable table)
		{
			DataSet ds = new DataSet();
			ds.Tables.Add(table);
			return LoadDataSet(procedureName, parameters, DEFAULT_TIMEOUT, ds);
		}

		/// <summary>
		/// Load DataSet, execute in transaction with copy table by bulk copy
		/// </summary>
		/// <param name="procedureName"></param>
		/// <param name="parameters"></param>
		/// <param name="connectionTimeout"></param>
		/// <param name="dataSet">Таблица загруженная на сервер при помощи bulk - copy</param>
		/// <returns></returns>
		public static DataSet LoadDataSet(string procedureName, IDictionary<string, object> parameters, int connectionTimeout, DataSet dataSet)
		{
			try
			{
				DataSet ds;
                if (parameters != null && SecurityManager.LoggedUser != null)
                    parameters[ParamNames.LoggedUserID] = SecurityManager.LoggedUser.Id;

                using (SqlConnection connection = new SqlConnection(ConnectionString))
				{
					using (var scope = DbExecutionScope.Start(procedureName, connectionTimeout, cached: false))
					{
						connection.Open();
						_commandParameters = AssignSqlParameters(connection, procedureName, parameters);
						scope.SetExecScript(BuildExecScript(procedureName, _commandParameters));
						if (ConfigurationUtil.IsUseCustomTransaction)
							throw new NotImplementedException();

						using (SqlTransaction transaction = connection.BeginTransaction())
						{
							try
							{
								foreach (DataTable table in dataSet.Tables)
								{
									SqlBulkCopyHelper.CopyToSqlTempTable(transaction, table, SqlBulkCopyHelper.ConstructOptions(transaction));
								}
								ds = SqlHelper.ExecuteDataset(
									transaction, CommandType.StoredProcedure, procedureName, connectionTimeout, _commandParameters);
								transaction.Commit();
							}
							catch
							{
								transaction.Rollback();
								throw;
							}

						}

						scope.SetRows(ds.Tables.Count > 0 ? ds.Tables[0].Rows.Count : 0);
					}
                }
                procedureConfigsByName.TryGetValue(procedureName, out ProcedureConfig config);
                config?.ProcessDataSet(ds);
                TranslateTypeNames(ds);
                return ds;
			}
			catch(Exception exp)
			{
				MessageAccessor.RememberFailedCall(exp, parameters);
				if (parameters != null && exp.Data != null)
				{
					exp.Data["Procedure"] = procedureName;
					foreach (KeyValuePair<string, object> parameter in parameters)
						exp.Data["Parameter: " + parameter.Key] = parameter.Value;
				}
				throw;
			}
		}

		// Колонки с названием типа кампании из iCampaignType: журналы (Campaigns) и статистика.
		private static readonly string[] TypeNameColumns = { "campaignTypeName", "campaign_type", "campaignType" };
		// Список выбора типа (отборы журналов и статистики, новая кампания): таблица с этим именем, колонка name.
		private const string TypeListTable = "campaign_type";
		private static readonly string[] TypeListColumns = { "name" };

		/// <summary>
		/// Названия типов кампаний процедуры берут из справочника базы по-русски: переводятся здесь, до того
		/// как таблицу увидят список, поиск, сортировка и выгрузка. В десктопе переводчика нет — строки не трогаются.
		/// </summary>
		private static void TranslateTypeNames(DataSet ds)
		{
			foreach (DataTable table in ds.Tables)
				foreach (string column in table.TableName == TypeListTable ? TypeListColumns : TypeNameColumns)
				{
					int i = table.Columns.IndexOf(column);
					if (i < 0 || table.Columns[i].DataType != typeof(string))
						continue;
					foreach (DataRow row in table.Rows)
						if (row[i] is string name && Tr.T(name) is string translated && translated != name)
						{
							row[i] = translated;
							row.AcceptChanges();
						}
				}
		}

		// Creates Sql Parameters array from Collection with parameters
		public static SqlParameter[] AssignSqlParameters(SqlConnection connection, string procedureName,
		                                                  IDictionary<string, object> parameterValues)
		{
			SqlParameter[] cmdParameters =
				SqlHelperParameterCache.GetSpParameterSet(connection, procedureName);

			string languageCode = _languageCodeProvider?.Invoke();
			SqlParameter[] cmdParametersWithValues = new SqlParameter[cmdParameters.Length];
			int j = 0;
			for (int i = 0; i < cmdParameters.Length; i++)
			{
				string parameterName = cmdParameters[i].ParameterName.Substring(1);
				if (languageCode != null
				    && string.Equals(parameterName, ParamNames.LanguageCode, StringComparison.OrdinalIgnoreCase)
				    && (parameterValues == null || !parameterValues.ContainsKey(parameterName)))
				{
					cmdParameters[i].Value = languageCode;
					cmdParametersWithValues[j++] = cmdParameters[i];
					continue;
				}
				if (parameterValues != null)
				{
					if (parameterValues.ContainsKey(parameterName))
					{
                        object val = parameterValues[parameterName];

                        if (val is FogSoft.WinForm.DataAccess.TvpValue tvp)
                        {
                            cmdParameters[i].SqlDbType = SqlDbType.Structured;
                            cmdParameters[i].TypeName = tvp.TypeName;
                            cmdParameters[i].Value = tvp.Table ?? (object)DBNull.Value;
                        }
                        else
                        {
                            cmdParameters[i].Value = val ?? DBNull.Value;
                        }
                    }
                    if (parameterValues.ContainsKey(parameterName)
					    || cmdParameters[i].Direction != ParameterDirection.Input)
					{
						cmdParametersWithValues[j++] = cmdParameters[i];
					}
				}
			}

			SqlParameter[] cmdParametersWithValuesToReturn = new SqlParameter[j];
			for (int i = 0; i < j; i++)
				cmdParametersWithValuesToReturn[i] = cmdParametersWithValues[i];

			return cmdParametersWithValuesToReturn;
		}

		public static Dictionary<string, object> CreateParametersDictionary()
		{
			return new Dictionary<string, object>(StringComparer.InvariantCultureIgnoreCase);
		}

		public static Dictionary<string, object> PrepareParameters(Entity entity)
		{
			return PrepareParameters(entity, InterfaceObjects.SimpleJournal, Constants.Actions.Load);
		}

		public static Dictionary<string, object> PrepareParameters(
			Entity entity,
			InterfaceObjects interfaceObject, string action)
		{
			Dictionary<string, object> parameters = CreateParametersDictionary();
			PrepareParameters(parameters, entity, interfaceObject, action);
			return parameters;
		}

		public static void PrepareParameters(
			Dictionary<string, object> parameters, Entity entity,
			InterfaceObjects interfaceObject, string action)
		{
			parameters[Constants.ParamNames.EntityId] = entity.Id.ToString();
			parameters[Constants.ParamNames.ModuleId] = ((int) interfaceObject).ToString();
			parameters[Constants.ParamNames.ActionName] = action;
		}

        public static string GetKeyFromParameters(SqlParameter[] parameters)
        {
            if (parameters == null || parameters.Length == 0)
                return string.Empty;

            // Сортируем параметры по имени, чтобы одинаковые массивы давали одинаковый результат
            var sortedParameters = parameters.OrderBy(p => p.ParameterName).ToArray();

            // Создаем строку, объединяя свойства каждого параметра
            var concatenated = string.Join(";", sortedParameters.Select(p =>
                $"{p.ParameterName}:{p.SqlDbType}:{p.Size}:{p.Value}"));

            // Вычисляем хэш (MD5, SHA256 или другой алгоритм)
            using (var hashAlgorithm = SHA256.Create())
            {
                var hashBytes = hashAlgorithm.ComputeHash(Encoding.UTF8.GetBytes(concatenated));
                return BitConverter.ToString(hashBytes).Replace("-", "").ToLower();
            }
        }

        /// <summary>
        /// Строит строку EXEC для запуска процедуры в Management Studio.
        /// </summary>
        private static string BuildExecScript(string procedureName, SqlParameter[] parameters)
        {
            if (parameters == null || parameters.Length == 0)
                return $"EXEC [dbo].[{procedureName.TrimStart('[').TrimEnd(']')}]";

            var sb = new StringBuilder();
            sb.AppendLine($"EXEC\t[dbo].[{procedureName.TrimStart('[').TrimEnd(']')}]");

            for (int i = 0; i < parameters.Length; i++)
            {
                SqlParameter p = parameters[i];
                bool isLast = i == parameters.Length - 1;
                bool isOutput = p.Direction == ParameterDirection.Output
                             || p.Direction == ParameterDirection.InputOutput;

                string valueStr = FormatSqlParamValue(p);
                string outputSuffix = isOutput ? "OUTPUT" : string.Empty;
                string comma = isLast ? string.Empty : ",";

                sb.AppendLine($"\t\t{p.ParameterName} = {valueStr} {outputSuffix} {comma}");
            }

            return sb.ToString();
        }

        private static string FormatSqlParamValue(SqlParameter p)
        {
            // OUTPUT-параметры без входного значения
            if (p.Direction == ParameterDirection.Output)
                return p.ParameterName;

            object val = p.Value;
            if (val == null || val == DBNull.Value)
                return "NULL";

            switch (p.SqlDbType)
            {
                case SqlDbType.Char:
                case SqlDbType.NChar:
                case SqlDbType.VarChar:
                case SqlDbType.NVarChar:
                case SqlDbType.Text:
                case SqlDbType.NText:
                    // Экранируем одиночные кавычки внутри строки
                    string escaped = val.ToString().Replace("'", "''");
                    return $"N'{escaped}'";

                case SqlDbType.DateTime:
                case SqlDbType.DateTime2:
                case SqlDbType.Date:
                case SqlDbType.SmallDateTime:
                    if (val is DateTime dt)
                        return $"N'{dt:dd.MM.yyyy HH:mm:ss}'";
                    return $"N'{val}'";

                case SqlDbType.Bit:
                    if (val is bool b)
                        return b ? "1" : "0";
                    return val.ToString();

                case SqlDbType.Decimal:
                case SqlDbType.Money:
                case SqlDbType.SmallMoney:
                case SqlDbType.Float:
                case SqlDbType.Real:
                    // Числа с плавающей точкой — инвариантная культура
                    return Convert.ToDecimal(val).ToString(System.Globalization.CultureInfo.InvariantCulture);

                default:
                    return val.ToString();
            }
        }
	}
}
