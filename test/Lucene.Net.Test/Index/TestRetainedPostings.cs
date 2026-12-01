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
using System.Collections.Generic;
using NUnit.Framework;

using WhitespaceAnalyzer = Lucene.Net.Analysis.WhitespaceAnalyzer;
using Document = Lucene.Net.Documents.Document;
using Field = Lucene.Net.Documents.Field;
using RAMDirectory = Lucene.Net.Store.RAMDirectory;
using LuceneTestCase = Lucene.Net.Util.LuceneTestCase;

namespace Lucene.Net.Index
{
	[TestFixture]
	public class TestRetainedPostings : LuceneTestCase
	{
		private const int Batches = 5;
		private const int DocsPerBatch = 2000;

		[Test]
		public virtual void TestBatchesIndexTheSameWithRetainedPostings()
		{
			foreach (int maxRetainedPostings in new[] { 0, 10, 1000000 })
			{
				RAMDirectory dir = new RAMDirectory();
				IndexWriter writer = new IndexWriter(dir, new WhitespaceAnalyzer(), true, IndexWriter.MaxFieldLength.UNLIMITED, null);
				writer.MaxRetainedPostings = maxRetainedPostings;

				for (int batch = 0; batch < Batches; batch++)
				{
					foreach (Document doc in CreateBatch(batch))
						writer.AddDocument(doc, null);
					writer.Commit(null);

					if (batch == 2)
						writer.ReleaseBufferedMemory();
				}
				writer.Close();

				AssertIndex(dir);
				dir.Close();
			}
		}

		[Test]
		public virtual void TestRetainedPostingsAreReusedByTheNextBatch()
		{
			long withoutRetaining = AllocatedByBatch(0);
			long withRetaining = AllocatedByBatch(1000000);

			System.Console.WriteLine("bytes allocated by a batch of " + DocsPerBatch + " documents: " + withoutRetaining + " without retained postings, " + withRetaining + " with");
			Assert.Less(withRetaining, withoutRetaining * 0.8, "retained postings should be reused, without: " + withoutRetaining + ", with: " + withRetaining);
		}

		[Test]
		public virtual void TestReleaseWhileDocumentsAreBuffered()
		{
			RAMDirectory dir = new RAMDirectory();
			IndexWriter writer = new IndexWriter(dir, new WhitespaceAnalyzer(), true, IndexWriter.MaxFieldLength.UNLIMITED, null);
			writer.MaxRetainedPostings = 1000000;

			for (int batch = 0; batch < Batches; batch++)
			{
				List<Document> docs = CreateBatch(batch);
				for (int i = 0; i < docs.Count; i++)
				{
					writer.AddDocument(docs[i], null);

					// postings in use by the buffered documents must stay, only the free ones are released
					if (i == docs.Count / 2)
						writer.ReleaseBufferedMemory();
				}
				writer.Commit(null);
			}

			writer.ReleaseBufferedMemory();
			writer.Close();

			AssertIndex(dir);
			dir.Close();
		}

		private static long AllocatedByBatch(int maxRetainedPostings)
		{
			RAMDirectory dir = new RAMDirectory();
			IndexWriter writer = new IndexWriter(dir, new WhitespaceAnalyzer(), true, IndexWriter.MaxFieldLength.UNLIMITED, null);
			writer.MaxRetainedPostings = maxRetainedPostings;
			writer.SetMergeScheduler(new SerialMergeScheduler(), null);

			List<List<Document>> batches = new List<List<Document>>();
			for (int batch = 0; batch < Batches; batch++)
				batches.Add(CreateBatch(batch));

			long allocated = 0;
			for (int batch = 0; batch < Batches; batch++)
			{
				long before = GC.GetAllocatedBytesForCurrentThread();
				foreach (Document doc in batches[batch])
					writer.AddDocument(doc, null);
				writer.Commit(null);

				// the first batches warm up, the last one is measured
				allocated = GC.GetAllocatedBytesForCurrentThread() - before;
			}

			writer.Close();
			dir.Close();
			return allocated;
		}

		private static List<Document> CreateBatch(int batch)
		{
			List<Document> docs = new List<Document>(DocsPerBatch);
			for (int i = 0; i < DocsPerBatch; i++)
			{
				Document doc = new Document();
				doc.Add(new Field("id", "b" + batch + "-" + i, Field.Store.NO, Field.Index.NOT_ANALYZED));
				doc.Add(new Field("body", "common w" + batch + "x" + i + " v" + (i % 97) + " u" + batch + "y" + i, Field.Store.NO, Field.Index.ANALYZED));
				docs.Add(doc);
			}
			return docs;
		}

		private static void AssertIndex(RAMDirectory dir)
		{
			IndexReader reader = IndexReader.Open(dir, true, null);
			Assert.AreEqual(Batches * DocsPerBatch, reader.NumDocs());
			Assert.AreEqual(Batches * DocsPerBatch, reader.DocFreq(new Term("body", "common"), null));
			for (int batch = 0; batch < Batches; batch++)
			{
				for (int i = 0; i < DocsPerBatch; i += 7)
				{
					Assert.AreEqual(1, reader.DocFreq(new Term("id", "b" + batch + "-" + i), null));
					Assert.AreEqual(1, reader.DocFreq(new Term("body", "w" + batch + "x" + i), null));
				}
			}
			reader.Close();
		}
	}
}
