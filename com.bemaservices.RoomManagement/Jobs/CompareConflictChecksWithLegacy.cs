// <copyright>
// Copyright by BEMA Software Services
//
// Licensed under the Rock Community License (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
// http://www.rockrms.com/license
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.
// </copyright>
//
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;

using com.bemaservices.RoomManagement.Model;

using Quartz;

using Rock;
using Rock.Attribute;
using Rock.Data;
using Rock.Jobs;

namespace com.bemaservices.RoomManagement.Jobs
{
    /// <summary>
    /// Temporary job that compares the conflict checker's results with the legacy conflict methods on the current database.
    /// It runs in batches so a long comparison never holds a page request. With no differences the job succeeds and its
    /// status message holds the summary and each method's timings; order-only differences end as a warning, and real differences or failed batches
    /// end as an exception. Both are logged to the exception log with every difference listed. Removed together with
    /// ReservationService.Legacy.cs once it shows no differences.
    /// </summary>
    /// <seealso cref="Rock.Jobs.RockJob" />
    [DisplayName( "Compare Conflict Checks With Legacy" )]
    [Description( "Temporary: compares the new conflict checks with the legacy ones on a test database and logs any differences as an exception." )]
    [DisallowConcurrentExecution]

    [IntegerField(
        "Command Timeout",
        Key = AttributeKey.CommandTimeoutSeconds,
        Description = "The number of seconds to wait for each database command before it times out.",
        IsRequired = false,
        DefaultIntegerValue = 3600,
        Order = 0 )]

    [TextField(
        "Reservation IDs",
        Key = AttributeKey.ReservationIds,
        Description = "A comma-separated list of reservation IDs to compare. Leave blank to compare every reservation, including denied, draft and cancelled ones.",
        IsRequired = false,
        Order = 1 )]

    [BooleanField(
        "Check Other Locations and Resources",
        Key = AttributeKey.AreOtherItemsChecked,
        Description = "Also checks each reservation against every booked location (and its parent) and every resource it doesn't have, as the reservation editor's dialogs do. Turn off on a large database to finish sooner.",
        DefaultBooleanValue = true,
        Order = 2 )]

    [IntegerField(
        "Batch Size",
        Key = AttributeKey.BatchSize,
        Description = "How many reservations each batch compares. Each batch uses a fresh database context and updates the job's status message when it finishes.",
        IsRequired = false,
        DefaultIntegerValue = 10,
        Order = 3 )]
    public class CompareConflictChecksWithLegacy : RockJob
    {
        #region Keys

        /// <summary>
        /// Attribute Keys
        /// </summary>
        private static class AttributeKey
        {
            public const string CommandTimeoutSeconds = "CommandTimeoutSeconds";
            public const string ReservationIds = "ReservationIds";
            public const string AreOtherItemsChecked = "AreOtherItemsChecked";
            public const string BatchSize = "BatchSize";
        }

        #endregion Keys

        /// <summary>
        /// The most differences the exception lists, so one systematic difference can't produce an unreadable log entry.
        /// </summary>
        private const int MaximumListedDifferences = 200;

        #region Execute

        /// <summary>
        /// Compares the chosen reservations in batches, keeping the status message current, then reports the result: the
        /// summary as the status message when nothing differs, or an exception listing every difference.
        /// </summary>
        public override void Execute()
        {
            var commandTimeout = GetAttributeValue( AttributeKey.CommandTimeoutSeconds ).AsIntegerOrNull() ?? 3600;
            var batchSize = Math.Max( 1, GetAttributeValue( AttributeKey.BatchSize ).AsIntegerOrNull() ?? 10 );
            var areOtherItemsChecked = GetAttributeValue( AttributeKey.AreOtherItemsChecked ).AsBooleanOrNull() ?? true;

            // Get the reservations to check
            var reservationIds = GetReservationIds( commandTimeout );
            if ( !reservationIds.Any() )
            {
                UpdateLastStatusMessage( "No reservations to compare." );
                return;
            }

            // Compare each batch in its own context, so one failing batch doesn't stop the rest
            var total = new ReservationConflictComparisonResult
            {
                Differences = new List<ReservationConflictDifference>(),
                MethodTimings = new List<ReservationConflictMethodTiming>()
            };
            var failedReservationIds = new List<int>();
            Exception firstFailure = null;
            var batchCount = ( int ) Math.Ceiling( reservationIds.Count / ( double ) batchSize );

            for ( var batchIndex = 0; batchIndex < batchCount; batchIndex++ )
            {
                var batchIds = reservationIds.Skip( batchIndex * batchSize ).Take( batchSize ).ToList();
                try
                {
                    var result = CompareBatch( batchIds, areOtherItemsChecked, commandTimeout );
                    total.ReservationCount += result.ReservationCount;
                    total.ComparisonCount += result.ComparisonCount;
                    total.LegacyElapsed += result.LegacyElapsed;
                    total.CheckerElapsed += result.CheckerElapsed;
                    total.Differences.AddRange( result.Differences );
                    AddMethodTimings( total.MethodTimings, result.MethodTimings );
                }
                catch ( Exception ex )
                {
                    failedReservationIds.AddRange( batchIds );
                    firstFailure = firstFailure ?? ex;
                }

                UpdateLastStatusMessage( string.Format( "Batch {0} of {1}. {2}", batchIndex + 1, batchCount, GetSummary( total, reservationIds.Count, failedReservationIds ) ) );
            }

            // Report the result, with each method's timings under the summary
            var summary = GetSummary( total, reservationIds.Count, failedReservationIds ) + Environment.NewLine + GetMethodTimingTable( total.MethodTimings );
            var realDifferenceCount = total.Differences.Count( d => !d.IsOrderOnly );

            if ( realDifferenceCount > 0 || failedReservationIds.Any() )
            {
                throw new Exception( GetReport( summary, total.Differences, failedReservationIds ), firstFailure );
            }

            if ( total.Differences.Any() )
            {
                // Order-only differences hold the same conflicts, so they warn instead of failing
                Result = summary;
                throw new RockJobWarningException( GetReport( summary, total.Differences, failedReservationIds ) );
            }

            UpdateLastStatusMessage( summary );
        }

        #endregion Execute

        #region Methods

        /// <summary>
        /// Gets the reservation IDs to check: the configured IDs that exist, or else every reservation, in ID order.
        /// </summary>
        /// <param name="commandTimeout">The database command timeout, in seconds.</param>
        /// <returns>The reservation IDs.</returns>
        private List<int> GetReservationIds( int commandTimeout )
        {
            using ( var rockContext = new RockContext() )
            {
                rockContext.Database.CommandTimeout = commandTimeout;
                var reservationQry = new ReservationService( rockContext ).Queryable();

                var configuredIds = GetAttributeValue( AttributeKey.ReservationIds ).SplitDelimitedValues().AsIntegerList();
                if ( configuredIds.Any() )
                {
                    reservationQry = reservationQry.Where( r => configuredIds.Contains( r.Id ) );
                }

                return reservationQry.Select( r => r.Id ).OrderBy( id => id ).ToList();
            }
        }

        /// <summary>
        /// Compares one batch of reservations in a fresh context. The other locations are every location on a reservation
        /// plus its parent, and the other resources are every resource, as the reservation editor's dialogs can check.
        /// </summary>
        /// <param name="reservationIds">The batch's reservation IDs.</param>
        /// <param name="areOtherItemsChecked">Whether to also check the other locations and resources.</param>
        /// <param name="commandTimeout">The database command timeout, in seconds.</param>
        /// <returns>The batch's comparison result.</returns>
        private ReservationConflictComparisonResult CompareBatch( List<int> reservationIds, bool areOtherItemsChecked, int commandTimeout )
        {
            using ( var rockContext = new RockContext() )
            {
                rockContext.Database.CommandTimeout = commandTimeout;
                var reservationService = new ReservationService( rockContext );

                var reservations = reservationService.Queryable()
                    .Where( r => reservationIds.Contains( r.Id ) )
                    .OrderBy( r => r.Id )
                    .ToList();

                // Get the other locations and resources
                var otherLocationIds = new List<int>();
                var otherResources = new List<Resource>();
                if ( areOtherItemsChecked )
                {
                    var bookedLocations = new ReservationLocationService( rockContext ).Queryable()
                        .Select( rl => new { rl.LocationId, rl.Location.ParentLocationId } )
                        .Distinct()
                        .ToList();
                    otherLocationIds = bookedLocations.Select( l => l.LocationId )
                        .Union( bookedLocations.Where( l => l.ParentLocationId.HasValue ).Select( l => l.ParentLocationId.Value ) )
                        .Distinct()
                        .ToList();
                    otherResources = new ResourceService( rockContext ).Queryable().ToList();
                }

                return reservationService.CompareConflictChecksWithLegacy( reservations, otherLocationIds, otherResources );
            }
        }

        /// <summary>
        /// Gets the one-line summary used for the status message and the top of the report.
        /// </summary>
        /// <param name="total">The comparison totals so far.</param>
        /// <param name="reservationCount">How many reservations the run checks.</param>
        /// <param name="failedReservationIds">The reservations in batches that failed.</param>
        /// <returns>The summary.</returns>
        private static string GetSummary( ReservationConflictComparisonResult total, int reservationCount, List<int> failedReservationIds )
        {
            var realDifferenceCount = total.Differences.Count( d => !d.IsOrderOnly );

            return string.Format(
                "Checked {0} of {1} reservations ({2} in failed batches): {3:N0} comparisons, {4} differences, {5} order-only. Legacy time {6:N1} s, checker time {7:N1} s.",
                total.ReservationCount,
                reservationCount,
                failedReservationIds.Count,
                total.ComparisonCount,
                realDifferenceCount,
                total.Differences.Count - realDifferenceCount,
                total.LegacyElapsed.TotalSeconds,
                total.CheckerElapsed.TotalSeconds );
        }

        /// <summary>
        /// Adds one batch's method timings to the run's totals, matching methods by name.
        /// </summary>
        /// <param name="totalTimings">The run's timings so far.</param>
        /// <param name="batchTimings">The batch's timings.</param>
        private static void AddMethodTimings( List<ReservationConflictMethodTiming> totalTimings, List<ReservationConflictMethodTiming> batchTimings )
        {
            foreach ( var batchTiming in batchTimings )
            {
                var totalTiming = totalTimings.FirstOrDefault( t => t.Method == batchTiming.Method );
                if ( totalTiming == null )
                {
                    totalTiming = new ReservationConflictMethodTiming { Method = batchTiming.Method };
                    totalTimings.Add( totalTiming );
                }

                totalTiming.LegacyCalls += batchTiming.LegacyCalls;
                totalTiming.LegacyElapsed += batchTiming.LegacyElapsed;
                totalTiming.CheckerCalls += batchTiming.CheckerCalls;
                totalTiming.CheckerElapsed += batchTiming.CheckerElapsed;
            }
        }

        /// <summary>
        /// Gets one line per method, slowest checker total first: each side's calls, total seconds and milliseconds per
        /// call, and the checker's total as a percentage of the legacy total.
        /// </summary>
        /// <param name="methodTimings">The run's method timings.</param>
        /// <returns>The timing lines.</returns>
        private static string GetMethodTimingTable( List<ReservationConflictMethodTiming> methodTimings )
        {
            var table = new StringBuilder();
            table.AppendLine( "Method | Legacy calls, s, ms/call | Checker calls, s, ms/call | Checker vs legacy" );

            foreach ( var timing in methodTimings.OrderByDescending( t => t.CheckerElapsed ) )
            {
                var ratio = timing.LegacyElapsed.TotalMilliseconds > 0
                    ? string.Format( "{0:N0}%", timing.CheckerElapsed.TotalMilliseconds * 100 / timing.LegacyElapsed.TotalMilliseconds )
                    : "n/a";

                table.AppendFormat(
                    "{0} | {1:N0}, {2:N1}, {3:N1} | {4:N0}, {5:N1}, {6:N1} | {7}",
                    timing.Method,
                    timing.LegacyCalls,
                    timing.LegacyElapsed.TotalSeconds,
                    timing.LegacyCalls > 0 ? timing.LegacyElapsed.TotalMilliseconds / timing.LegacyCalls : 0,
                    timing.CheckerCalls,
                    timing.CheckerElapsed.TotalSeconds,
                    timing.CheckerCalls > 0 ? timing.CheckerElapsed.TotalMilliseconds / timing.CheckerCalls : 0,
                    ratio );
                table.AppendLine();
            }

            return table.ToString();
        }

        /// <summary>
        /// Gets the exception log report: the summary, the reservations in failed batches, then each difference with both
        /// values, real differences first.
        /// </summary>
        /// <param name="summary">The run's summary.</param>
        /// <param name="differences">The differences found.</param>
        /// <param name="failedReservationIds">The reservations in batches that failed.</param>
        /// <returns>The report text.</returns>
        private static string GetReport( string summary, List<ReservationConflictDifference> differences, List<int> failedReservationIds )
        {
            var report = new StringBuilder();
            report.AppendLine( summary );

            if ( failedReservationIds.Any() )
            {
                report.AppendLine();
                report.AppendFormat( "Failed batches (see the inner exception) held reservations: {0}", string.Join( ", ", failedReservationIds ) );
                report.AppendLine();
            }

            var orderedDifferences = differences
                .OrderBy( d => d.IsOrderOnly )
                .ThenBy( d => d.ReservationId )
                .ThenBy( d => d.Method )
                .ToList();

            foreach ( var difference in orderedDifferences.Take( MaximumListedDifferences ) )
            {
                report.AppendLine();
                report.AppendFormat( "{0} ({1}) | {2}({3}) | {4}", difference.ReservationName, difference.ReservationId, difference.Method, difference.Arguments, difference.IsOrderOnly ? "Order only" : "Different" );
                report.AppendLine();
                report.AppendLine( "  Legacy:  " + difference.LegacyValue );
                report.AppendLine( "  Checker: " + difference.CheckerValue );
            }

            if ( orderedDifferences.Count > MaximumListedDifferences )
            {
                report.AppendLine();
                report.AppendFormat( "...and {0} more differences not listed.", orderedDifferences.Count - MaximumListedDifferences );
                report.AppendLine();
            }

            return report.ToString();
        }

        #endregion Methods
    }
}
