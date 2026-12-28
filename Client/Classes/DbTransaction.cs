using System;
using FogSoft.WinForm.DataAccess;

namespace Merlin.Classes
{
	/// <summary>Работа одной транзакцией базы; общее для десктопа и веба.</summary>
	internal static class DbTransaction
	{
		internal static void Run(System.Action work)
		{
			DataAccessor.BeginTransaction();
			try
			{
				work();
				DataAccessor.CommitTransaction();
			}
			catch
			{
				try
				{
					DataAccessor.RollbackTransaction();
				}
				catch (Exception)
				{
					// Сервер мог откатить транзакцию сам (жертва взаимоблокировки) — Rollback тогда бросает,
					// и его ошибка заслонила бы настоящую причину; транзакция в любом случае закрыта.
				}
				throw;
			}
		}
	}
}
