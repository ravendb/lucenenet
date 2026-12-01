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

using LuceneTestCase = Lucene.Net.Util.LuceneTestCase;

namespace Lucene.Net.Store
{
	[TestFixture]
	public class TestIndexOutputStrings : LuceneTestCase
	{
		[Test]
		public virtual void TestStringsAreReadBackAfterTheBufferIsReused()
		{
			Random random = new Random(27880);
			List<string> strings = new List<string> { "", "a", "😀 emoji", "שלום", new string('x', 40 * 1024), "short after a long one", new string('é', 20000), "\u0000" };
			for (int i = 0; i < 500; i++)
			{
				char[] chars = new char[random.Next(0, 300)];
				for (int j = 0; j < chars.Length; j++)
					chars[j] = (char) random.Next(32, 0xD7FF);
				strings.Add(new string(chars));
			}

			RAMDirectory dir = new RAMDirectory();
			IndexOutput output = dir.CreateOutput("strings", null);
			foreach (string s in strings)
				output.WriteString(s);
			output.Close();

			IndexInput input = dir.OpenInput("strings", null);
			foreach (string s in strings)
				Assert.AreEqual(s, input.ReadString(null));
			input.Close();
			dir.Close();
		}

		[Test]
		public virtual void TestWritingAStringAllocatesNoBuffer()
		{
			RAMDirectory dir = new RAMDirectory();
			IndexOutput output = dir.CreateOutput("strings", null);
			string value = "a stored field value of a document";

			for (int i = 0; i < 1000; i++)
				output.WriteString(value);

			const int count = 10000;
			long before = GC.GetAllocatedBytesForCurrentThread();
			for (int i = 0; i < count; i++)
				output.WriteString(value);
			double perString = (double) (GC.GetAllocatedBytesForCurrentThread() - before) / count;

			output.Close();
			dir.Close();

			// what is left is the RAM file, which grows by about the size of the written bytes (36 per string here)
			System.Console.WriteLine("bytes allocated per WriteString: " + perString);
			Assert.Less(perString, 64, "bytes allocated per WriteString");
		}
	}
}
