/* 
 * Licensed to the Apache Software Foundation (ASF) under one or more
 * contributor license agreements.  See the NOTICE file distributed with
 * this work for additional information regarding copyright ownership.
 * The ASF licenses this file to You under the Apache License, Version 2.0
 * (the "License"); you may not use this file except in compliance with
 * the License.  You may obtain a copy of the License at
 * 
 * http://www.apache.org/licenses/LICENSE-2.0
 * 
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

using System;
using System.Buffers;
using System.Text;
using Lucene.Net.Store;
using Lucene.Net.Support;
using Lucene.Net.Util;
using Lucene.Net.Util.Lucene4x;
using static Lucene.Net.Util.UnmanagedStringArray;
using Directory = Lucene.Net.Store.Directory;

namespace Lucene.Net.Index
{
    /// <summary>This stores a monotonically increasing set of &lt;Term, TermInfo&gt; pairs in a
    /// Directory.  Pairs are accessed either by Term or by ordinal position the
    /// set.  
    /// </summary>

    sealed class TermInfosReader : IDisposable
	{
		private readonly Directory directory;
		private readonly String segment;

        private bool isDisposed;

		private readonly LightWeightThreadLocal<ThreadResources> threadResources = new LightWeightThreadLocal<ThreadResources>();
		private readonly SegmentTermEnum origEnum;
		private readonly long size;
		
		private readonly int totalIndexInterval;
		
		private const int DEFAULT_CACHE_SIZE = 1024;
		
	    private class CloneableTerm : DoubleBarrelLRUCache.CloneableKey
	    {
	        internal Term term;

	        public CloneableTerm(Term t)
	        {
	            this.term = t;
	        }

	        public override bool Equals(object other)
	        {
	            CloneableTerm t = (CloneableTerm)other;
	            return this.term.Equals(t.term);
	        }

	        public override int GetHashCode()
	        {
	            return term.GetHashCode();
	        }

	        public override object Clone()
	        {
	            return new CloneableTerm(term);
	        }
	    }

        private readonly ArrayHolder _termsIndexCache;

        private readonly DoubleBarrelLRUCache<CloneableTerm, TermInfo> termInfoCache = new DoubleBarrelLRUCache<CloneableTerm, TermInfo>(DEFAULT_CACHE_SIZE);

		/// <summary> Per-thread resources managed by ThreadLocal</summary>
		private sealed class ThreadResources
		{
			internal SegmentTermEnum termEnum;

			internal readonly CloneableTerm lookupKey = new CloneableTerm(null);
		}
		
		internal TermInfosReader(Directory dir, System.String seg, FieldInfos fis, int readBufferSize, int indexDivisor, IState state)
		{
			bool success = false;
			
			if (indexDivisor < 1 && indexDivisor != - 1)
			{
				throw new System.ArgumentException("indexDivisor must be -1 (don't load terms index) or greater than 0: got " + indexDivisor);
			}
			
			try
			{
				directory = dir;
				segment = seg;
				
				origEnum = new SegmentTermEnum(directory.OpenInput(segment + "." + IndexFileNames.TERMS_EXTENSION, readBufferSize, state), fis, false, state);
				size = origEnum.size;

				if (indexDivisor != - 1)
				{
					// Load terms index
					totalIndexInterval = origEnum.indexInterval * indexDivisor;
                    _termsIndexCache = directory.GetCache(segment + "." + IndexFileNames.TERMS_INDEX_EXTENSION, fis, readBufferSize, indexDivisor, state);
					_termsIndexCache.AddRef();
                }
				else
				{
					// Do not load terms index:
					totalIndexInterval = - 1;
				}
				success = true;
			}
			finally
			{
				// With lock-less commits, it's entirely possible (and
				// fine) to hit a FileNotFound exception above. In
				// this case, we want to explicitly close any subset
				// of things that were opened so that we don't have to
				// wait for a GC to do so.
				if (!success)
				{
					Dispose();
				}
			}
		}

        public int SkipInterval
        {
            get { return origEnum.skipInterval; }
        }

        public int MaxSkipLevels
        {
            get { return origEnum.maxSkipLevels; }
        }

        public void Dispose()
        {
            if (isDisposed)
                return;

			GC.SuppressFinalize(this);

            // Move to protected method if class becomes unsealed
            if (origEnum != null)
                origEnum.Dispose();
            threadResources.Dispose();

            _termsIndexCache?.ReleaseRef();
			// not disposing the cache here, since it might be still in use
            //_termsIndexCache?.Dispose();

            isDisposed = true;
        }

        ~TermInfosReader()
        {
            // each TermInfosReader holds a cache (ArrayHolder) which is created upon creation of the TermInfosReader instance.
            // in the past we created a new ArrayHolder when creating a new TermInfosReader instance.
            // if it wasn't disposed, nothing happened since we have a finalizer for the ArrayHolder.
            // we changed the implementation and now this cache is shared between different instances of TermInfosReader.
            // when TermInfosReader isn't disposed we are still holding a reference to the ArrayHolder.

            // releasing the reference for the cached ArrayHolder will match the previous behaviour.
            _termsIndexCache?.ReleaseRef();
        }
		
		/// <summary>Returns the number of term/value pairs in the set. </summary>
		internal long Size()
		{
			return size;
		}
		
		private ThreadResources GetThreadResources(IState state)
		{
			ThreadResources resources = threadResources.Get(state);
			if (resources == null)
			{
				resources = new ThreadResources { termEnum = Terms(state) };
				// Cache does not have to be thread-safe, it is only used by one thread at the same time
				threadResources.Set(resources);
			}
			return resources;
		}

        /// <summary>Returns the offset of the greatest index entry which is less than or equal to term.</summary>
        private unsafe int GetIndexOffset(Term term)
        {
            int lo = 0; // binary search unmanagedIndexTerms[]
            int hi = _termsIndexCache.UnmanagedIndexTerms.Length - 1;

            byte[] arr = null;
            Span<byte> stringAsBytes;
            var stringAsSpan = term.Text.AsSpan();

            var strSize = Encoding.UTF8.GetMaxByteCount(term.Text.Length);
            if (strSize <= 256) // allocate on the stack
            {
                Span<byte> stackAlloc = stackalloc byte[strSize];
                Encoding.UTF8.TryGetBytes(stringAsSpan, stackAlloc, out var bytesWritten);
                stringAsBytes = stackAlloc.Slice(0, bytesWritten);
            }
            else
            {
                var pooledSize = BitUtil.NextHighestPowerOfTwo(strSize);
                arr = ArrayPool<byte>.Shared.Rent(pooledSize);
                Encoding.UTF8.TryGetBytes(stringAsSpan, arr, out var bytesWritten);
                stringAsBytes = new Span<byte>(arr, 0, bytesWritten);
            }

            try
            {
                while (hi >= lo)
                {
                    int mid = Number.URShift((lo + hi), 1);
                    int delta = CompareTerms(term.Field, stringAsBytes, stringAsSpan, _termsIndexCache.UnmanagedIndexTerms[mid]);
                    if (delta < 0)
                        hi = mid - 1;
                    else if (delta > 0)
                        lo = mid + 1;
                    else
                        return mid;
                }

                return hi;
            }
            finally
            {
                if (arr != null)
                    ArrayPool<byte>.Shared.Return(arr);
            }
        }

        private static int CompareTerms(string field, Span<byte> stringAsBytes, ReadOnlySpan<char> stringAsChar, (string Field, UnmanagedString Text) tuple)
        {
            if (ReferenceEquals(field, tuple.Field))
                return UnmanagedString.CompareOrdinal(stringAsBytes, stringAsChar, tuple.Text);

            return String.CompareOrdinal(field, tuple.Field);
        }
		
        private void SeekEnum(SegmentTermEnum enumerator, int indexOffset, IState state)
        {
            enumerator.Seek(_termsIndexCache.IndexPointers[indexOffset], ((long)indexOffset * totalIndexInterval) - 1, _termsIndexCache.UnmanagedIndexTerms[indexOffset], _termsIndexCache.TermInfos[indexOffset], state);
		}
		
		/// <summary>Returns the TermInfo for a Term in the set, or null. </summary>
		internal TermInfo Get(Term term, IState state)
		{
			return Get(term, true, state);
		}

		/// <summary>Returns the TermInfo for a Term in the set, or null, without the terms cache. For lookups that
		/// are not repeated, such as applying deletes: they neither pay for the cache nor push other terms out of it.</summary>
		internal TermInfo GetWithoutCache(Term term, IState state)
		{
			return Get(term, false, state);
		}
		
		/// <summary>Returns the TermInfo for a Term in the set, or null. </summary>
		private TermInfo Get(Term term, bool useCache, IState state)
		{
			if (size == 0)
				return default;
			
			EnsureIndexIsRead();
			
			TermInfo ti;
			ThreadResources resources = GetThreadResources(state);
		    DoubleBarrelLRUCache<CloneableTerm, TermInfo> cache = null;
			
			if (useCache)
			{
				cache = termInfoCache;
				// check the cache first if the term was recently looked up
				// (a Term is immutable, so the cache keys do not need a copy of it)
				resources.lookupKey.term = term;
				ti = cache.Get(resources.lookupKey);
				resources.lookupKey.term = null;
				if (ti.IsEmpty == false)
				{
					return ti;
				}
			}
			
			// optimize sequential access: first try scanning cached enum w/o seeking
			// (the comparisons with the enum don't create its current and previous terms)
			SegmentTermEnum enumerator = resources.termEnum;
			if (enumerator.HasTerm && ((enumerator.HasPrev && enumerator.CompareToPrev(term) > 0) || enumerator.CompareToTerm(term) >= 0))
			{
				int enumOffset = (int) (enumerator.position / totalIndexInterval) + 1;
				if (_termsIndexCache.UnmanagedIndexTerms.Length == enumOffset || term.CompareTo(_termsIndexCache.UnmanagedIndexTerms[enumOffset]) < 0)
				{
					// no need to seek
					
					int numScans = enumerator.ScanTo(term, state);
					if (enumerator.HasTerm && enumerator.CompareToTerm(term) == 0)
					{
						ti = enumerator.TermInfo();
						if (cache != null && numScans > 1)
						{
							// we only  want to put this TermInfo into the cache if
							// scanEnum skipped more than one dictionary entry.
							// This prevents RangeQueries or WildcardQueries to 
							// wipe out the cache when they iterate over a large numbers
							// of terms in order
							cache.Put(new CloneableTerm(term), ti);
						}
					}
					else
					{
						ti = default;
					}
					
					return ti;
				}
			}
			
			// random-access: must seek
			SeekEnum(enumerator, GetIndexOffset(term), state);
			enumerator.ScanTo(term, state);
			if (enumerator.HasTerm && enumerator.CompareToTerm(term) == 0)
			{
				ti = enumerator.TermInfo();
				if (cache != null)
				{
					cache.Put(new CloneableTerm(term), ti);
				}
			}
			else
			{
				ti = default;
			}
			return ti;
		}
						
		private void EnsureIndexIsRead()
		{
			if (_termsIndexCache.UnmanagedIndexTerms == null)
			{
				throw new SystemException("terms index was not loaded when this reader was created");
			}
		}
		
		/// <summary>Returns the position of a Term in the set or -1. </summary>
		internal long GetPosition(Term term, IState state)
		{
			if (size == 0)
				return - 1;
			
			EnsureIndexIsRead();
			int indexOffset = GetIndexOffset(term);
			
			SegmentTermEnum enumerator = GetThreadResources(state).termEnum;
			SeekEnum(enumerator, indexOffset, state);
			
			while (term.CompareTo(enumerator.Term) > 0 && enumerator.Next(state))
			{
			}
			
			if (term.CompareTo(enumerator.Term) == 0)
				return enumerator.position;
			else
				return - 1;
		}
		
		/// <summary>Returns an enumeration of all the Terms and TermInfos in the set. </summary>
		public SegmentTermEnum Terms(IState state)
		{
			return (SegmentTermEnum) origEnum.Clone(state);
		}
		
		/// <summary>Returns an enumeration of terms starting at or after the named term. </summary>
		public SegmentTermEnum Terms(Term term, IState state)
		{
			// don't use the cache in this call because we want to reposition the
			// enumeration
			Get(term, false, state);
			return (SegmentTermEnum) GetThreadResources(state).termEnum.Clone(state);
		}
	}
}