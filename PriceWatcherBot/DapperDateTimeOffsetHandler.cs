using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Dapper;

namespace PriceWatcherBot
{
    public sealed class DapperDateTimeOffsetHandler : SqlMapper.TypeHandler<DateTimeOffset>
    {
        public override void SetValue(IDbDataParameter parameter, DateTimeOffset value)
            => parameter.Value = value.ToString("o", CultureInfo.InvariantCulture);

        public override DateTimeOffset Parse(object value)
        {
            return value switch
            {
                DateTimeOffset dto => dto,
                DateTime dt => new DateTimeOffset(dt, TimeSpan.Zero),
                long unixSeconds => DateTimeOffset.FromUnixTimeSeconds(unixSeconds),
                double unixDbl => DateTimeOffset.FromUnixTimeSeconds((long)unixDbl),
                string s when DateTimeOffset.TryParse(
                    s, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var dto) => dto,
                string s when DateTimeOffset.TryParse(s, out var dto2) => dto2,
                _ => throw new DataException($"Cannot parse {value?.GetType().FullName} to DateTimeOffset.")
            };
        }
    }
}
