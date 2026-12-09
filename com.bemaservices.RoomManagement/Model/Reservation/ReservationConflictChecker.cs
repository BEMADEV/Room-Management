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
using System.Data.Entity;
using System.Linq;
using Rock;
using Rock.Data;
using Rock.Model;

namespace com.bemaservices.RoomManagement.Model
{
    /// <summary>
    /// Finds the conflicts between reservations and the existing reservations they share locations or resources with. Every
    /// existing reservation that could conflict with any of the checked reservations is loaded in one query, each location's
    /// ancestors and descendants are looked up once, and each reservation's occurrences are worked out once and reused for all
    /// of its location and resource checks. Call <see cref="Check" /> for each reservation, then ask the result what it needs.
    /// Locations and resources that aren't on the reservations yet, like one being added in the reservation editor, can be
    /// checked too if they're passed to the constructor, <see cref="ForEveryLocation" /> checks against every booked
    /// location, as the location picker needs, and <see cref="ForResource" /> loads only what one resource check needs.
    /// </summary>
    internal class ReservationConflictChecker
    {
        #region Fields

        private readonly DateTime _now;
        private readonly LocationFamilyCache _locationFamilies;
        private readonly HashSet<int> _extraLocationFamilyIds;
        private readonly HashSet<int> _extraResourceIds;
        private readonly CandidateScope _candidateScope;
        private readonly List<Reservation> _candidateReservations;

        #endregion

        #region Enums

        /// <summary>
        /// Which existing reservations the checker loads.
        /// </summary>
        private enum CandidateScope
        {
            /// <summary>
            /// Those sharing a location (or one of its ancestors or descendants) or a resource with a checked reservation,
            /// or one of the extra locations and resources.
            /// </summary>
            RelatedLocationsAndResources,

            /// <summary>
            /// Every existing reservation, for the location picker.
            /// </summary>
            EveryLocation,

            /// <summary>
            /// Only those booking one of the extra resources. The location checks aren't available.
            /// </summary>
            ExtraResourcesOnly
        }

        #endregion

        #region Constructors

        /// <summary>
        /// Initializes a new instance of the <see cref="ReservationConflictChecker" /> class and loads the existing reservations
        /// that could conflict with any of the given reservations.
        /// </summary>
        /// <param name="reservationService">The reservation service used to load the existing reservations.</param>
        /// <param name="reservations">The reservations that will be checked.</param>
        /// <param name="arePotentialConflictsReturned">if set to <c>true</c>, check against requested but not yet booked reservations instead.</param>
        /// <param name="extraLocationIds">Locations that will be checked but aren't on the reservations, or <c>null</c>.</param>
        /// <param name="extraResourceIds">Resources that will be checked but aren't on the reservations, or <c>null</c>.</param>
        public ReservationConflictChecker( ReservationService reservationService, List<Reservation> reservations, bool arePotentialConflictsReturned, IEnumerable<int> extraLocationIds = null, IEnumerable<int> extraResourceIds = null )
            : this( reservationService, reservations, arePotentialConflictsReturned, extraLocationIds, extraResourceIds, CandidateScope.RelatedLocationsAndResources )
        {
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="ReservationConflictChecker" /> class and loads the existing reservations
        /// in the given scope that could conflict with any of the given reservations.
        /// </summary>
        /// <param name="reservationService">The reservation service used to load the existing reservations.</param>
        /// <param name="reservations">The reservations that will be checked.</param>
        /// <param name="arePotentialConflictsReturned">if set to <c>true</c>, check against requested but not yet booked reservations instead.</param>
        /// <param name="extraLocationIds">Locations that will be checked but aren't on the reservations, or <c>null</c>.</param>
        /// <param name="extraResourceIds">Resources that will be checked but aren't on the reservations, or <c>null</c>.</param>
        /// <param name="candidateScope">Which existing reservations to load.</param>
        private ReservationConflictChecker( ReservationService reservationService, List<Reservation> reservations, bool arePotentialConflictsReturned, IEnumerable<int> extraLocationIds, IEnumerable<int> extraResourceIds, CandidateScope candidateScope )
        {
            _now = RockDateTime.Now;
            _candidateScope = candidateScope;
            _locationFamilies = new LocationFamilyCache( new LocationService( ( RockContext ) reservationService.Context ) );
            _extraLocationFamilyIds = new HashSet<int>( ( extraLocationIds ?? Enumerable.Empty<int>() ).SelectMany( locationId => _locationFamilies.GetFamilyIds( locationId ) ) );
            _extraResourceIds = new HashSet<int>( extraResourceIds ?? Enumerable.Empty<int>() );
            _candidateReservations = GetCandidateReservations( reservationService, reservations, arePotentialConflictsReturned );
        }

        /// <summary>
        /// Creates a checker whose reserved-location check counts every location booked by an overlapping existing reservation,
        /// not just locations related to the reservation's own. The location picker uses this to mark every location that's
        /// taken at the reservation's times.
        /// </summary>
        /// <param name="reservationService">The reservation service used to load the existing reservations.</param>
        /// <param name="reservation">The reservation that will be checked.</param>
        /// <param name="arePotentialConflictsReturned">if set to <c>true</c>, check against requested but not yet booked reservations instead.</param>
        /// <returns>The conflict checker.</returns>
        public static ReservationConflictChecker ForEveryLocation( ReservationService reservationService, Reservation reservation, bool arePotentialConflictsReturned )
        {
            return new ReservationConflictChecker( reservationService, new List<Reservation> { reservation }, arePotentialConflictsReturned, null, null, CandidateScope.EveryLocation );
        }

        /// <summary>
        /// Creates a checker for one resource's checks only: it loads just the existing reservations that book the resource
        /// and skips the location lookups, which a resource check never uses. Its results for that resource match a full
        /// checker's, since every resource check already ignores reservations without the resource. The location checks
        /// throw, since this checker doesn't load what they need.
        /// </summary>
        /// <param name="reservationService">The reservation service used to load the existing reservations.</param>
        /// <param name="reservation">The reservation that will be checked.</param>
        /// <param name="arePotentialConflictsReturned">if set to <c>true</c>, check against requested but not yet booked reservations instead.</param>
        /// <param name="resourceId">The resource that will be checked; it doesn't have to be on the reservation.</param>
        /// <returns>The conflict checker.</returns>
        public static ReservationConflictChecker ForResource( ReservationService reservationService, Reservation reservation, bool arePotentialConflictsReturned, int resourceId )
        {
            return new ReservationConflictChecker( reservationService, new List<Reservation> { reservation }, arePotentialConflictsReturned, null, new[] { resourceId }, CandidateScope.ExtraResourcesOnly );
        }

        #endregion

        #region Methods

        /// <summary>
        /// Starts the conflict checks for one reservation, narrowing the loaded existing reservations to the ones that share a
        /// location (or one of that location's ancestors or descendants) or a resource with it.
        /// </summary>
        /// <param name="reservation">The reservation to check; it must be one of the reservations the checker was created with.</param>
        /// <returns>The reservation's conflict checks.</returns>
        public ReservationCheck Check( Reservation reservation )
        {
            return new ReservationCheck( this, reservation );
        }

        /// <summary>
        /// Loads, in one query, every existing reservation that could conflict with any of the given reservations: it must pass
        /// <see cref="ReservationExtensionMethods.ValidExistingReservations" />, share a location (or one of that location's
        /// ancestors or descendants) or a resource with one of them or with the extra locations and resources, and pass the date prefilter
        /// <see cref="ReservationExtensionMethods.GetReservationSummaries" /> applies, widened to cover every reservation's
        /// windows. This is a superset; each reservation's checks narrow it down further.
        /// </summary>
        /// <param name="reservationService">The reservation service.</param>
        /// <param name="reservations">The reservations being checked.</param>
        /// <param name="arePotentialConflictsReturned">if set to <c>true</c>, load requested but not yet booked reservations instead.</param>
        /// <returns>The candidate reservations, ordered by identifier, with their schedules, locations and resources loaded.</returns>
        private List<Reservation> GetCandidateReservations( ReservationService reservationService, List<Reservation> reservations, bool arePotentialConflictsReturned )
        {
            // A resource-only checker needs neither the reservations' locations nor their other resources
            var isResourceOnly = _candidateScope == CandidateScope.ExtraResourcesOnly;

            var locationIds = isResourceOnly
                ? new List<int>()
                : reservations
                    .SelectMany( r => r.ReservationLocations.Select( rl => rl.LocationId ) )
                    .Distinct()
                    .SelectMany( locationId => _locationFamilies.GetFamilyIds( locationId ) )
                    .Union( _extraLocationFamilyIds )
                    .ToList();

            var resourceIds = isResourceOnly
                ? _extraResourceIds.ToList()
                : reservations
                    .SelectMany( r => r.ReservationResources.Select( rr => rr.ResourceId ) )
                    .Union( _extraResourceIds )
                    .ToList();

            if ( _candidateScope != CandidateScope.EveryLocation && !locationIds.Any() && !resourceIds.Any() )
            {
                return new List<Reservation>();
            }

            // Cover both windows of every reservation; GetReservationSummaries reapplies each exact window later
            var windows = reservations
                .SelectMany( r => new[] { ConflictWindow.ForConflicts( r, _now ), ConflictWindow.ForBookedQuantity( r, _now ) } )
                .ToList();
            var earliestStart = windows.Min( w => w.Start );
            var latestEnd = windows.Max( w => w.End );

            // Not tracked, so callers that save their context afterward (like the workflow actions) don't also carry every candidate
            var qry = reservationService.Queryable( "Schedule,ReservationLocations.Location,ReservationResources.Resource,ReservationResources.ReservationLocation,ReservationDoorLockSchedules" )
                .AsNoTracking()
                .ValidExistingReservations( null, arePotentialConflictsReturned );

            if ( _candidateScope != CandidateScope.EveryLocation )
            {
                qry = qry.Where( r =>
                    r.ReservationLocations.Any( rl => locationIds.Contains( rl.LocationId ) ) ||
                    r.ReservationResources.Any( rr => resourceIds.Contains( rr.ResourceId ) ) );
            }

            return qry
                .Where( r => r.FirstOccurrenceStartDateTime == null || r.FirstOccurrenceStartDateTime <= latestEnd )
                .Where( r => r.LastOccurrenceEndDateTime == null || r.LastOccurrenceEndDateTime >= earliestStart )
                .OrderBy( r => r.Id )
                .ToList();
        }

        #endregion

        #region Helper Classes

        /// <summary>
        /// The conflict checks for one reservation. Each window's occurrences are worked out the first time a check needs them
        /// and reused for every later check.
        /// </summary>
        internal class ReservationCheck
        {
            private readonly ReservationConflictChecker _checker;
            private readonly Reservation _reservation;
            private readonly HashSet<int> _relatedLocationIds;
            private readonly HashSet<int> _checkedResourceIds;
            private readonly List<Reservation> _relatedReservations;
            private List<ReservationSummary> _newSummaries;
            private List<ReservationSummary> _existingSummaries;
            private List<ReservationSummary> _bookedNewSummaries;
            private List<ReservationSummary> _bookedExistingSummaries;

            /// <summary>
            /// Initializes a new instance of the <see cref="ReservationCheck" /> class.
            /// </summary>
            /// <param name="checker">The checker that loaded the existing reservations.</param>
            /// <param name="reservation">The reservation being checked.</param>
            public ReservationCheck( ReservationConflictChecker checker, Reservation reservation )
            {
                _checker = checker;
                _reservation = reservation;

                // A resource-only checker skips the location lookups and checks just its extra resources
                if ( checker._candidateScope == CandidateScope.ExtraResourcesOnly )
                {
                    _relatedLocationIds = new HashSet<int>();
                    _checkedResourceIds = new HashSet<int>( checker._extraResourceIds );
                }
                else
                {
                    _relatedLocationIds = new HashSet<int>( reservation.ReservationLocations.SelectMany( rl => checker._locationFamilies.GetFamilyIds( rl.LocationId ) ) );
                    _checkedResourceIds = new HashSet<int>( reservation.ReservationResources.Select( rr => rr.ResourceId ).Union( checker._extraResourceIds ) );
                }

                // Narrow the candidates to those sharing a location or resource being checked; a reservation never conflicts with itself
                var checkedLocationIds = new HashSet<int>( _relatedLocationIds.Union( checker._extraLocationFamilyIds ) );
                _relatedReservations = checker._candidateReservations
                    .Where( r => r.Id != reservation.Id )
                    .Where( r =>
                        checker._candidateScope == CandidateScope.EveryLocation ||
                        r.ReservationLocations.Any( rl => checkedLocationIds.Contains( rl.LocationId ) ) ||
                        r.ReservationResources.Any( rr => _checkedResourceIds.Contains( rr.ResourceId ) ) )
                    .ToList();
            }

            /// <summary>
            /// Gets the reservation's own occurrences in the conflict window.
            /// </summary>
            private List<ReservationSummary> NewSummaries
            {
                get
                {
                    LoadConflictWindowSummaries();
                    return _newSummaries;
                }
            }

            /// <summary>
            /// Gets the related existing reservations' occurrences in the conflict window.
            /// </summary>
            private List<ReservationSummary> ExistingSummaries
            {
                get
                {
                    LoadConflictWindowSummaries();
                    return _existingSummaries;
                }
            }

            /// <summary>
            /// Gets the locations the reservation can't use: every non-denied location booked by an overlapping existing reservation
            /// that shares a related location (or any existing reservation, for <see cref="ForEveryLocation" />), plus those
            /// locations' descendants and, optionally, their ancestors.
            /// </summary>
            /// <param name="areAncestorsReturned">if set to <c>true</c>, the booked locations' ancestors are included too.</param>
            /// <returns>The reserved location identifiers.</returns>
            public HashSet<int> GetReservedLocationIds( bool areAncestorsReturned = true )
            {
                EnsureLocationsAreChecked();

                var bookedLocationIds = ExistingSummaries
                    .Where( s => _checker._candidateScope == CandidateScope.EveryLocation || s.ReservationLocations.Any( rl => _relatedLocationIds.Contains( rl.LocationId ) ) )
                    .ToList()
                    .WhereConflictsExist( NewSummaries )
                    .SelectMany( s => s.ReservationLocations
                        .Where( rl => rl.ApprovalState != ReservationLocationApprovalState.Denied )
                        .Select( rl => rl.LocationId ) )
                    .Distinct()
                    .ToList();

                var reservedLocationIds = new HashSet<int>( bookedLocationIds );
                foreach ( var locationId in bookedLocationIds )
                {
                    reservedLocationIds.UnionWith( _checker._locationFamilies.GetDescendantIds( locationId ) );
                    if ( areAncestorsReturned )
                    {
                        reservedLocationIds.UnionWith( _checker._locationFamilies.GetAncestorIds( locationId ) );
                    }
                }

                return reservedLocationIds;
            }

            /// <summary>
            /// Lists the non-denied bookings of a location's family (the location, its descendants and its ancestors) by
            /// overlapping existing reservations.
            /// </summary>
            /// <param name="locationId">The location identifier.</param>
            /// <returns>The distinct location conflicts.</returns>
            public List<ReservationConflict> GetLocationConflicts( int locationId )
            {
                EnsureLocationsAreChecked();

                var familyIds = new HashSet<int>( _checker._locationFamilies.GetFamilyIds( locationId ) );
                return ExistingSummaries
                    .Where( s => s.ReservationLocations.Any( rl => familyIds.Contains( rl.LocationId ) ) )
                    .ToList()
                    .WhereConflictsExist( NewSummaries )
                    .SelectMany( s => s.ReservationLocations
                        .Where( rl => rl.ApprovalState != ReservationLocationApprovalState.Denied && familyIds.Contains( rl.LocationId ) )
                        .Select( rl => new ReservationConflict
                        {
                            LocationId = rl.LocationId,
                            LocationName = rl.Location.Name,
                            ReservationId = rl.ReservationId,
                            ReservationName = rl.Reservation.Name,
                            ReservationSchedule = rl.Reservation.Schedule.ToFriendlyScheduleText()
                        } ) )
                    .Distinct()
                    .ToList();
            }

            /// <summary>
            /// Gets how many of a resource are left once the most booked at once by overlapping existing reservations is taken out.
            /// </summary>
            /// <param name="resource">The resource.</param>
            /// <returns>The available quantity, or <c>null</c> if the resource's quantity isn't limited.</returns>
            public int? GetAvailableResourceQuantity( Resource resource )
            {
                if ( !resource.Quantity.HasValue )
                {
                    return null;
                }

                return resource.Quantity - GetBookedResourceQuantity( resource.Id );
            }

            /// <summary>
            /// Gets the most of a resource booked at once by existing reservations overlapping any one of the reservation's
            /// occurrences in the booked-quantity window.
            /// </summary>
            /// <param name="resourceId">The resource identifier.</param>
            /// <returns>The peak booked quantity, or 0 if the reservation has no occurrences in the window.</returns>
            public int GetBookedResourceQuantity( int resourceId )
            {
                // The booked-quantity window is wider than the conflict window, so its occurrences are worked out separately
                if ( _bookedNewSummaries == null )
                {
                    var bookedQuantityWindow = ConflictWindow.ForBookedQuantity( _reservation, _checker._now );
                    _bookedNewSummaries = bookedQuantityWindow.GetSummaries( new List<Reservation> { _reservation } );
                    _bookedExistingSummaries = bookedQuantityWindow.GetSummaries( _relatedReservations.Where( r => r.ReservationResources.Any( rr => _checkedResourceIds.Contains( rr.ResourceId ) ) ) );
                }

                var existingSummariesWithResource = _bookedExistingSummaries
                    .Where( s => s.ReservationResources.Any( rr => rr.ResourceId == resourceId ) )
                    .ToList();

                var reservedQuantities = _bookedNewSummaries
                    .Select( newSummary => newSummary.MatchingSummaries( existingSummariesWithResource ).ReservedResourceQuantity( resourceId ) )
                    .ToList();

                return reservedQuantities.Any() ? reservedQuantities.Max() : 0;
            }

            /// <summary>
            /// Lists the non-denied, quantified bookings of a resource by overlapping existing reservations.
            /// </summary>
            /// <param name="resourceId">The resource identifier.</param>
            /// <returns>The distinct resource conflicts.</returns>
            public List<ReservationConflict> GetResourceConflicts( int resourceId )
            {
                return ExistingSummaries
                    .Where( s => s.ReservationResources.Any( rr => rr.ResourceId == resourceId ) )
                    .ToList()
                    .WhereConflictsExist( NewSummaries )
                    .SelectMany( s => s.ReservationResources
                        .Where( rr => rr.ApprovalState != ReservationResourceApprovalState.Denied && rr.ResourceId == resourceId && rr.Quantity.HasValue )
                        .Select( rr => new ReservationConflict
                        {
                            ResourceId = rr.ResourceId,
                            ResourceName = rr.Resource.Name,
                            ResourceQuantity = rr.Quantity.Value,
                            ReservationId = rr.ReservationId,
                            ReservationName = rr.Reservation.Name,
                            ReservationSchedule = rr.Reservation.Schedule.ToFriendlyScheduleText()
                        } ) )
                    .Distinct()
                    .ToList();
            }

            /// <summary>
            /// Stops a location check on a resource-only checker, which didn't load the reservations sharing a location and so
            /// would quietly miss their conflicts.
            /// </summary>
            /// <exception cref="InvalidOperationException">The checker was created with <see cref="ForResource" />.</exception>
            private void EnsureLocationsAreChecked()
            {
                if ( _checker._candidateScope == CandidateScope.ExtraResourcesOnly )
                {
                    throw new InvalidOperationException( "A resource-only conflict checker can't check locations." );
                }
            }

            /// <summary>
            /// Works out the reservation's and the related existing reservations' occurrences in the conflict window, if that
            /// hasn't been done yet.
            /// </summary>
            private void LoadConflictWindowSummaries()
            {
                if ( _newSummaries == null )
                {
                    var conflictWindow = ConflictWindow.ForConflicts( _reservation, _checker._now );
                    _newSummaries = conflictWindow.GetSummaries( new List<Reservation> { _reservation } );
                    _existingSummaries = conflictWindow.GetSummaries( _relatedReservations );
                }
            }
        }

        /// <summary>
        /// A time window for the conflict checks.
        /// </summary>
        internal struct ConflictWindow
        {
            /// <summary>
            /// Initializes a new instance of the <see cref="ConflictWindow" /> struct.
            /// </summary>
            /// <param name="start">The window start.</param>
            /// <param name="end">The window end.</param>
            private ConflictWindow( DateTime start, DateTime end )
            {
                Start = start;
                End = end;
            }

            /// <summary>
            /// Gets the window start.
            /// </summary>
            public DateTime Start { get; }

            /// <summary>
            /// Gets the window end.
            /// </summary>
            public DateTime End { get; }

            /// <summary>
            /// The window for conflict lists: from now, or the first occurrence if that's later, to the last occurrence, or a year from now.
            /// </summary>
            /// <param name="reservation">The reservation being checked.</param>
            /// <param name="now">The current time.</param>
            /// <returns>The conflict window.</returns>
            public static ConflictWindow ForConflicts( Reservation reservation, DateTime now )
            {
                var start = now;
                if ( reservation.FirstOccurrenceStartDateTime.HasValue && reservation.FirstOccurrenceStartDateTime > start )
                {
                    start = reservation.FirstOccurrenceStartDateTime.Value;
                }

                return new ConflictWindow( start, reservation.LastOccurrenceEndDateTime ?? now.AddYears( 1 ) );
            }

            /// <summary>
            /// The window for booked resource quantities: from the first occurrence, or a month ago, to the last occurrence, or a year from now.
            /// </summary>
            /// <param name="reservation">The reservation being checked.</param>
            /// <param name="now">The current time.</param>
            /// <returns>The booked-quantity window.</returns>
            public static ConflictWindow ForBookedQuantity( Reservation reservation, DateTime now )
            {
                return new ConflictWindow(
                    reservation.FirstOccurrenceStartDateTime ?? now.AddMonths( -1 ),
                    reservation.LastOccurrenceEndDateTime ?? now.AddYears( 1 ) );
            }

            /// <summary>
            /// Gets the reservations' occurrences in this window, the same way the database-backed checks do.
            /// </summary>
            /// <param name="reservations">The reservations, already loaded.</param>
            /// <returns>The reservation summaries.</returns>
            public List<ReservationSummary> GetSummaries( IEnumerable<Reservation> reservations )
            {
                return reservations.AsQueryable().GetReservationSummaries( Start, End );
            }
        }

        /// <summary>
        /// Caches each location's descendants and ancestors for one conflict check, since each lookup is a separate recursive query.
        /// </summary>
        internal class LocationFamilyCache
        {
            private readonly LocationService _locationService;
            private readonly Dictionary<int, List<int>> _descendantIdsByLocationId = new Dictionary<int, List<int>>();
            private readonly Dictionary<int, List<int>> _ancestorIdsByLocationId = new Dictionary<int, List<int>>();

            /// <summary>
            /// Initializes a new instance of the <see cref="LocationFamilyCache" /> class.
            /// </summary>
            /// <param name="locationService">The location service used for the lookups.</param>
            public LocationFamilyCache( LocationService locationService )
            {
                _locationService = locationService;
            }

            /// <summary>
            /// Gets the location's identifier followed by its descendants' and ancestors' identifiers.
            /// </summary>
            /// <param name="locationId">The location identifier.</param>
            /// <returns>The family's location identifiers.</returns>
            public List<int> GetFamilyIds( int locationId )
            {
                var familyIds = new List<int> { locationId };
                familyIds.AddRange( GetDescendantIds( locationId ) );
                familyIds.AddRange( GetAncestorIds( locationId ) );
                return familyIds;
            }

            /// <summary>
            /// Gets the identifiers of the location's descendants.
            /// </summary>
            /// <param name="locationId">The location identifier.</param>
            /// <returns>The descendants' location identifiers.</returns>
            public List<int> GetDescendantIds( int locationId )
            {
                List<int> descendantIds;
                if ( !_descendantIdsByLocationId.TryGetValue( locationId, out descendantIds ) )
                {
                    descendantIds = _locationService.GetAllDescendentIds( locationId ).ToList();
                    _descendantIdsByLocationId.Add( locationId, descendantIds );
                }

                return descendantIds;
            }

            /// <summary>
            /// Gets the identifiers of the location's ancestors.
            /// </summary>
            /// <param name="locationId">The location identifier.</param>
            /// <returns>The ancestors' location identifiers.</returns>
            public List<int> GetAncestorIds( int locationId )
            {
                List<int> ancestorIds;
                if ( !_ancestorIdsByLocationId.TryGetValue( locationId, out ancestorIds ) )
                {
                    ancestorIds = _locationService.GetAllAncestorIds( locationId ).ToList();
                    _ancestorIdsByLocationId.Add( locationId, ancestorIds );
                }

                return ancestorIds;
            }
        }

        #endregion
    }
}
