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
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

namespace com.bemaservices.RoomManagement.Model
{
    /// <summary>
    /// Runs every public conflict method both through <see cref="ReservationConflictChecker" /> and through its Legacy* copy
    /// in ReservationService.Legacy.cs, and lists where they disagree. Temporary: used only by the Compare Conflict Checks With
    /// Legacy job, and deleted with the Legacy file once a real database shows no differences.
    /// </summary>
    public partial class ReservationService
    {
        #region Conflict Check Comparison

        /// <summary>
        /// The route passed to the conflict HTML builders. Both sides get the same one, so it never causes a difference.
        /// </summary>
        private const string ComparisonDetailPageRoute = "/ReservationDetail";

        /// <summary>
        /// Compares the checker's conflict results with the legacy per-query results for each of the given reservations,
        /// treating each one in turn as the reservation being checked against all the others. Both booked and potential
        /// (requested but not yet booked) conflicts are compared, as is the batch <see cref="GenerateConflictInfo(List{Reservation}, string, bool)" />
        /// the Conflicting Reservation List uses. Nothing is saved.
        /// </summary>
        /// <param name="reservations">The reservations to check, loaded from this service's context.</param>
        /// <param name="otherLocationIds">Locations to check that aren't on a reservation, as ReservationDetail's location dialog does.</param>
        /// <param name="otherResources">Resources to check that aren't on a reservation, as ReservationDetail's resource dialog does.</param>
        /// <returns>The differences found, with counts and timings.</returns>
        public ReservationConflictComparisonResult CompareConflictChecksWithLegacy( List<Reservation> reservations, List<int> otherLocationIds, List<Resource> otherResources )
        {
            var comparison = new ConflictComparison();

            foreach ( var arePotentialConflictsReturned in new[] { false, true } )
            {
                // The batch method the Conflicting Reservation List uses, against the single legacy method per reservation
                var batchConflictInfo = comparison.TimeChecker( "GenerateConflictInfo (batch)", () => GenerateConflictInfo( reservations, ComparisonDetailPageRoute, arePotentialConflictsReturned ) );

                foreach ( var reservation in reservations )
                {
                    var flagText = arePotentialConflictsReturned ? "potential" : "booked";
                    comparison.SetReservation( reservation );

                    string batchInfo;
                    batchConflictInfo.TryGetValue( reservation.Id, out batchInfo );
                    comparison.CompareHtml( "GenerateConflictInfo (batch)", flagText,
                        comparison.TimeLegacy( "GenerateConflictInfo (batch)", () => LegacyGenerateConflictInfo( reservation, ComparisonDetailPageRoute, arePotentialConflictsReturned ) ),
                        batchInfo );

                    comparison.CompareHtml( "GenerateConflictInfo", flagText,
                        comparison.TimeLegacy( "GenerateConflictInfo", () => LegacyGenerateConflictInfo( reservation, ComparisonDetailPageRoute, arePotentialConflictsReturned ) ),
                        comparison.TimeChecker( "GenerateConflictInfo", () => GenerateConflictInfo( reservation, ComparisonDetailPageRoute, arePotentialConflictsReturned ) ) );

                    // Every combination the editor, the location picker and the workflow actions use
                    foreach ( var filterByLocations in new[] { true, false } )
                    {
                        foreach ( var areAncestorsReturned in new[] { true, false } )
                        {
                            comparison.CompareIdSets( "GetReservedLocationIds",
                                string.Format( "{0}, filterByLocations: {1}, areAncestorsReturned: {2}", flagText, filterByLocations, areAncestorsReturned ),
                                comparison.TimeLegacy( "GetReservedLocationIds", () => LegacyGetReservedLocationIds( reservation, filterByLocations, arePotentialConflictsReturned, areAncestorsReturned ) ),
                                comparison.TimeChecker( "GetReservedLocationIds", () => GetReservedLocationIds( reservation, filterByLocations, arePotentialConflictsReturned, areAncestorsReturned ) ) );
                        }
                    }

                    // The reservation's own locations, then the others the editor's dialog could add
                    var locationIds = reservation.ReservationLocations.Select( rl => rl.LocationId ).Union( otherLocationIds ).Distinct();
                    foreach ( var locationId in locationIds )
                    {
                        var arguments = string.Format( "{0}, locationId: {1}", flagText, locationId );
                        comparison.CompareConflicts( "GetConflictsForLocationId", arguments,
                            comparison.TimeLegacy( "GetConflictsForLocationId", () => LegacyGetConflictsForLocationId( locationId, reservation, arePotentialConflictsReturned ) ),
                            comparison.TimeChecker( "GetConflictsForLocationId", () => GetConflictsForLocationId( locationId, reservation, arePotentialConflictsReturned ) ) );

                        comparison.CompareHtml( "BuildLocationConflictHtmlList", arguments,
                            comparison.TimeLegacy( "BuildLocationConflictHtmlList", () => LegacyBuildLocationConflictHtmlList( reservation, locationId, ComparisonDetailPageRoute, arePotentialConflictsReturned ) ),
                            comparison.TimeChecker( "BuildLocationConflictHtmlList", () => BuildLocationConflictHtmlList( reservation, locationId, ComparisonDetailPageRoute, arePotentialConflictsReturned ) ) );
                    }

                    // The reservation's own resources, then the others the editor's dialog could add
                    var resources = reservation.ReservationResources.Select( rr => rr.Resource )
                        .Union( otherResources )
                        .GroupBy( r => r.Id )
                        .Select( g => g.First() );
                    foreach ( var resource in resources )
                    {
                        var arguments = string.Format( "{0}, resourceId: {1}", flagText, resource.Id );
                        comparison.CompareValues( "GetAvailableResourceQuantity", arguments,
                            comparison.TimeLegacy( "GetAvailableResourceQuantity", () => LegacyGetAvailableResourceQuantity( resource, reservation, arePotentialConflictsReturned ) ),
                            comparison.TimeChecker( "GetAvailableResourceQuantity", () => GetAvailableResourceQuantity( resource, reservation, arePotentialConflictsReturned ) ) );

                        comparison.CompareValues( "GetBookedResourceQuantity", arguments,
                            comparison.TimeLegacy( "GetBookedResourceQuantity", () => LegacyGetBookedResourceQuantity( resource, reservation, arePotentialConflictsReturned ) ),
                            comparison.TimeChecker( "GetBookedResourceQuantity", () => GetBookedResourceQuantity( resource, reservation, arePotentialConflictsReturned ) ) );

                        comparison.CompareConflicts( "GetConflictsForResourceId", arguments,
                            comparison.TimeLegacy( "GetConflictsForResourceId", () => LegacyGetConflictsForResourceId( resource.Id, reservation, arePotentialConflictsReturned ) ),
                            comparison.TimeChecker( "GetConflictsForResourceId", () => GetConflictsForResourceId( resource.Id, reservation, arePotentialConflictsReturned ) ) );

                        comparison.CompareHtml( "BuildResourceConflictHtmlList", arguments,
                            comparison.TimeLegacy( "BuildResourceConflictHtmlList", () => LegacyBuildResourceConflictHtmlList( reservation, resource.Id, ComparisonDetailPageRoute, arePotentialConflictsReturned ) ),
                            comparison.TimeChecker( "BuildResourceConflictHtmlList", () => BuildResourceConflictHtmlList( reservation, resource.Id, ComparisonDetailPageRoute, arePotentialConflictsReturned ) ) );
                    }
                }
            }

            // The resource picker has no legacy copy; it used to call the legacy booked quantity once per resource and state set
            foreach ( var reservation in reservations )
            {
                comparison.SetReservation( reservation );
                var availabilities = comparison.TimeChecker( "GetResourceAvailabilities", () => GetResourceAvailabilities( reservation, true, 0, new List<int>() ) );
                foreach ( var availability in availabilities )
                {
                    var resource = otherResources.FirstOrDefault( r => r.Id == availability.ResourceId );
                    if ( resource == null )
                    {
                        continue;
                    }

                    var arguments = string.Format( "resourceId: {0}", resource.Id );
                    comparison.CompareValues( "GetResourceAvailabilities.ReservedQuantity", arguments,
                        comparison.TimeLegacy( "GetResourceAvailabilities", () => LegacyGetBookedResourceQuantity( resource, reservation, false ) ),
                        availability.ReservedQuantity );

                    comparison.CompareValues( "GetResourceAvailabilities.ConflictedQuantity", arguments,
                        comparison.TimeLegacy( "GetResourceAvailabilities", () => LegacyGetBookedResourceQuantity( resource, reservation, true ) ),
                        availability.ConflictedQuantity );
                }
            }

            return comparison.GetResult( reservations.Count );
        }

        #endregion

        #region Helper Classes

        /// <summary>
        /// Collects the differences and timings for one comparison run.
        /// </summary>
        private class ConflictComparison
        {
            private static readonly Regex ListItemRegex = new Regex( "<li>.*?</li>", RegexOptions.Compiled );

            private readonly List<ReservationConflictDifference> _differences = new List<ReservationConflictDifference>();
            private readonly Dictionary<string, ReservationConflictMethodTiming> _methodTimings = new Dictionary<string, ReservationConflictMethodTiming>();
            private TimeSpan _legacyElapsed;
            private TimeSpan _checkerElapsed;
            private Reservation _reservation;
            private int _comparisonCount;

            /// <summary>
            /// Sets the reservation the next differences belong to.
            /// </summary>
            /// <param name="reservation">The reservation being checked.</param>
            public void SetReservation( Reservation reservation )
            {
                _reservation = reservation;
            }

            /// <summary>
            /// Runs a legacy method, adding its time to the legacy total and to the method's legacy timing.
            /// </summary>
            /// <typeparam name="T">The result type.</typeparam>
            /// <param name="methodName">The public method the call is timed under.</param>
            /// <param name="method">The legacy method call.</param>
            /// <returns>The method's result.</returns>
            public T TimeLegacy<T>( string methodName, Func<T> method )
            {
                return Time( methodName, true, method );
            }

            /// <summary>
            /// Runs a checker-based method, adding its time to the checker total and to the method's checker timing.
            /// </summary>
            /// <typeparam name="T">The result type.</typeparam>
            /// <param name="methodName">The public method the call is timed under.</param>
            /// <param name="method">The checker-based method call.</param>
            /// <returns>The method's result.</returns>
            public T TimeChecker<T>( string methodName, Func<T> method )
            {
                return Time( methodName, false, method );
            }

            /// <summary>
            /// Compares two simple values, such as quantities.
            /// </summary>
            /// <param name="method">The method compared.</param>
            /// <param name="arguments">The arguments it was called with.</param>
            /// <param name="legacyValue">The legacy result.</param>
            /// <param name="checkerValue">The checker's result.</param>
            public void CompareValues( string method, string arguments, int? legacyValue, int? checkerValue )
            {
                _comparisonCount++;
                if ( legacyValue != checkerValue )
                {
                    AddDifference( method, arguments, FormatValue( legacyValue ), FormatValue( checkerValue ), false );
                }
            }

            /// <summary>
            /// Compares two location ID lists as sets. The legacy lists can repeat an ID; the checker's never do, which isn't
            /// a difference because every caller only asks whether an ID is in the list.
            /// </summary>
            /// <param name="method">The method compared.</param>
            /// <param name="arguments">The arguments it was called with.</param>
            /// <param name="legacyIds">The legacy result.</param>
            /// <param name="checkerIds">The checker's result.</param>
            public void CompareIdSets( string method, string arguments, List<int> legacyIds, List<int> checkerIds )
            {
                _comparisonCount++;
                var legacySet = new SortedSet<int>( legacyIds ?? new List<int>() );
                var checkerSet = new SortedSet<int>( checkerIds ?? new List<int>() );
                if ( !legacySet.SetEquals( checkerSet ) )
                {
                    AddDifference( method, arguments,
                        "Only legacy: " + string.Join( ", ", legacySet.Except( checkerSet ) ),
                        "Only checker: " + string.Join( ", ", checkerSet.Except( legacySet ) ),
                        false );
                }
            }

            /// <summary>
            /// Compares two conflict lists by every field, including names. The same conflicts in a different order are
            /// reported as an order-only difference.
            /// </summary>
            /// <param name="method">The method compared.</param>
            /// <param name="arguments">The arguments it was called with.</param>
            /// <param name="legacyConflicts">The legacy result.</param>
            /// <param name="checkerConflicts">The checker's result.</param>
            public void CompareConflicts( string method, string arguments, List<ReservationConflict> legacyConflicts, List<ReservationConflict> checkerConflicts )
            {
                _comparisonCount++;
                var legacyKeys = ( legacyConflicts ?? new List<ReservationConflict>() ).Select( FormatConflict ).ToList();
                var checkerKeys = ( checkerConflicts ?? new List<ReservationConflict>() ).Select( FormatConflict ).ToList();
                if ( !legacyKeys.SequenceEqual( checkerKeys ) )
                {
                    var isOrderOnly = legacyKeys.OrderBy( k => k ).SequenceEqual( checkerKeys.OrderBy( k => k ) );
                    AddDifference( method, arguments, string.Join( "\n", legacyKeys ), string.Join( "\n", checkerKeys ), isOrderOnly );
                }
            }

            /// <summary>
            /// Compares two conflict messages. The legacy methods return <c>null</c> where the checker can return an empty string
            /// for "no conflicts", so those count as the same. The same list items in a different order are reported as an
            /// order-only difference.
            /// </summary>
            /// <param name="method">The method compared.</param>
            /// <param name="arguments">The arguments it was called with.</param>
            /// <param name="legacyHtml">The legacy result.</param>
            /// <param name="checkerHtml">The checker's result.</param>
            public void CompareHtml( string method, string arguments, string legacyHtml, string checkerHtml )
            {
                _comparisonCount++;
                legacyHtml = legacyHtml ?? string.Empty;
                checkerHtml = checkerHtml ?? string.Empty;
                if ( legacyHtml != checkerHtml )
                {
                    var legacyItems = ListItemRegex.Matches( legacyHtml ).Cast<Match>().Select( m => m.Value ).OrderBy( v => v );
                    var checkerItems = ListItemRegex.Matches( checkerHtml ).Cast<Match>().Select( m => m.Value ).OrderBy( v => v );
                    var isOrderOnly = legacyHtml.Length == checkerHtml.Length && legacyItems.SequenceEqual( checkerItems );
                    AddDifference( method, arguments, legacyHtml, checkerHtml, isOrderOnly );
                }
            }

            /// <summary>
            /// Gets the run's result.
            /// </summary>
            /// <param name="reservationCount">The number of reservations checked.</param>
            /// <returns>The comparison result.</returns>
            public ReservationConflictComparisonResult GetResult( int reservationCount )
            {
                return new ReservationConflictComparisonResult
                {
                    ReservationCount = reservationCount,
                    ComparisonCount = _comparisonCount,
                    LegacyElapsed = _legacyElapsed,
                    CheckerElapsed = _checkerElapsed,
                    Differences = _differences,
                    MethodTimings = _methodTimings.Values.OrderBy( t => t.Method ).ToList()
                };
            }

            /// <summary>
            /// Runs a method, adding its time to that side's total and to the method's timing for that side.
            /// </summary>
            /// <typeparam name="T">The result type.</typeparam>
            /// <param name="methodName">The public method the call is timed under.</param>
            /// <param name="isLegacy">if set to <c>true</c>, the call is a legacy one; otherwise a checker-based one.</param>
            /// <param name="method">The method call.</param>
            /// <returns>The method's result.</returns>
            private T Time<T>( string methodName, bool isLegacy, Func<T> method )
            {
                var stopwatch = Stopwatch.StartNew();
                try
                {
                    return method();
                }
                finally
                {
                    stopwatch.Stop();

                    // Add the call to its method's timing, creating that on the method's first call
                    ReservationConflictMethodTiming timing;
                    if ( !_methodTimings.TryGetValue( methodName, out timing ) )
                    {
                        timing = new ReservationConflictMethodTiming { Method = methodName };
                        _methodTimings.Add( methodName, timing );
                    }

                    if ( isLegacy )
                    {
                        _legacyElapsed += stopwatch.Elapsed;
                        timing.LegacyCalls++;
                        timing.LegacyElapsed += stopwatch.Elapsed;
                    }
                    else
                    {
                        _checkerElapsed += stopwatch.Elapsed;
                        timing.CheckerCalls++;
                        timing.CheckerElapsed += stopwatch.Elapsed;
                    }
                }
            }

            /// <summary>
            /// Records a difference for the current reservation.
            /// </summary>
            /// <param name="method">The method compared.</param>
            /// <param name="arguments">The arguments it was called with.</param>
            /// <param name="legacyValue">The legacy result, as text.</param>
            /// <param name="checkerValue">The checker's result, as text.</param>
            /// <param name="isOrderOnly">if set to <c>true</c>, the results hold the same items in a different order.</param>
            private void AddDifference( string method, string arguments, string legacyValue, string checkerValue, bool isOrderOnly )
            {
                _differences.Add( new ReservationConflictDifference
                {
                    ReservationId = _reservation.Id,
                    ReservationName = _reservation.Name,
                    Method = method,
                    Arguments = arguments,
                    LegacyValue = legacyValue,
                    CheckerValue = checkerValue,
                    IsOrderOnly = isOrderOnly
                } );
            }

            /// <summary>
            /// Formats a nullable quantity for display.
            /// </summary>
            /// <param name="value">The value.</param>
            /// <returns>The value, or "null".</returns>
            private static string FormatValue( int? value )
            {
                return value.HasValue ? value.Value.ToString() : "null";
            }

            /// <summary>
            /// Formats every field of a conflict, since <see cref="ReservationConflict.Equals(ReservationConflict)" /> ignores names.
            /// </summary>
            /// <param name="conflict">The conflict.</param>
            /// <returns>The conflict as one line of text.</returns>
            private static string FormatConflict( ReservationConflict conflict )
            {
                return string.Format( "R{0} '{1}' | L{2} '{3}' | Res{4} '{5}' x{6} | {7}",
                    conflict.ReservationId, conflict.ReservationName,
                    conflict.LocationId, conflict.LocationName,
                    conflict.ResourceId, conflict.ResourceName, conflict.ResourceQuantity,
                    conflict.ReservationSchedule );
            }
        }

        #endregion
    }

    #region Comparison Results

    /// <summary>
    /// The result of <see cref="ReservationService.CompareConflictChecksWithLegacy" />. Temporary, like the comparison.
    /// </summary>
    public class ReservationConflictComparisonResult
    {
        /// <summary>
        /// Gets or sets the number of reservations checked.
        /// </summary>
        public int ReservationCount { get; set; }

        /// <summary>
        /// Gets or sets the number of method results compared.
        /// </summary>
        public int ComparisonCount { get; set; }

        /// <summary>
        /// Gets or sets the total time spent in the legacy methods.
        /// </summary>
        public TimeSpan LegacyElapsed { get; set; }

        /// <summary>
        /// Gets or sets the total time spent in the checker-based methods.
        /// </summary>
        public TimeSpan CheckerElapsed { get; set; }

        /// <summary>
        /// Gets or sets the differences found.
        /// </summary>
        public List<ReservationConflictDifference> Differences { get; set; }

        /// <summary>
        /// Gets or sets the call counts and times for each public method compared, by method name.
        /// </summary>
        public List<ReservationConflictMethodTiming> MethodTimings { get; set; }
    }

    /// <summary>
    /// The calls and time one public method took on each side of the comparison. The two sides' call counts can differ:
    /// the batch <c>GenerateConflictInfo</c> and <c>GetResourceAvailabilities</c> answer in one checker call what takes one
    /// legacy call per reservation or per resource. Temporary, like the comparison.
    /// </summary>
    public class ReservationConflictMethodTiming
    {
        /// <summary>
        /// Gets or sets the public method's name.
        /// </summary>
        public string Method { get; set; }

        /// <summary>
        /// Gets or sets the number of legacy calls.
        /// </summary>
        public int LegacyCalls { get; set; }

        /// <summary>
        /// Gets or sets the total time spent in the legacy calls.
        /// </summary>
        public TimeSpan LegacyElapsed { get; set; }

        /// <summary>
        /// Gets or sets the number of checker-based calls.
        /// </summary>
        public int CheckerCalls { get; set; }

        /// <summary>
        /// Gets or sets the total time spent in the checker-based calls.
        /// </summary>
        public TimeSpan CheckerElapsed { get; set; }
    }

    /// <summary>
    /// One place where a checker-based method and its legacy copy disagree. Temporary, like the comparison.
    /// </summary>
    public class ReservationConflictDifference
    {
        /// <summary>
        /// Gets or sets the identifier of the reservation being checked.
        /// </summary>
        public int ReservationId { get; set; }

        /// <summary>
        /// Gets or sets the name of the reservation being checked.
        /// </summary>
        public string ReservationName { get; set; }

        /// <summary>
        /// Gets or sets the method compared.
        /// </summary>
        public string Method { get; set; }

        /// <summary>
        /// Gets or sets the arguments the method was called with.
        /// </summary>
        public string Arguments { get; set; }

        /// <summary>
        /// Gets or sets the legacy result, as text.
        /// </summary>
        public string LegacyValue { get; set; }

        /// <summary>
        /// Gets or sets the checker's result, as text.
        /// </summary>
        public string CheckerValue { get; set; }

        /// <summary>
        /// Gets or sets a value indicating whether the results hold the same items in a different order.
        /// </summary>
        public bool IsOrderOnly { get; set; }
    }

    #endregion
}
